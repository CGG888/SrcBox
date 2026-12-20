using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests;

[TestClass]
public class BrowseSessionTests
{
    private sealed class FakeEngine : IBrowsePreviewEngine
    {
        public readonly ConcurrentQueue<string> Loads = new();
        public readonly ConcurrentQueue<(string Url, int FrameNumber)> Frames = new();
        public Func<string, bool> CanDecode = _ => true;
        public Func<int> FrameWidth = () => 32;
        public int Stops;
        public int Disposed;
        private string? _url;
        private int _frames;

        public void Load(string url)
        {
            _url = url;
            _frames = 0;
            Loads.Enqueue(url);
        }

        public bool TryCaptureFrame(out MpvRawFrame? frame)
        {
            frame = null;
            if (_url == null || !CanDecode(_url)) return false;
            _frames++;
            int w = FrameWidth(), h = 18;
            var pixels = new byte[w * h * 4];
            pixels[0] = (byte)_frames;
            frame = new MpvRawFrame { Pixels = pixels, Width = w, Height = h, Stride = w * 4 };
            Frames.Enqueue((_url, _frames));
            return true;
        }

        public void Stop() => Interlocked.Increment(ref Stops);
        public void Dispose() => Interlocked.Increment(ref Disposed);
    }

    private static Channel Ch(string name) => new() { Id = name, Name = name };

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 2500)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) Assert.Fail("condition was not reached in time");
            await Task.Delay(5);
        }
    }

    [TestMethod]
    public async Task Rotation_VisitsSlotsInOrder_WithOneDecoderAndFreshUrlEveryActivation()
    {
        var engine = new FakeEngine();
        var channels = new[] { Ch("A"), Ch("B"), Ch("C") };
        int aCalls = 0;
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        var activeChanges = new ConcurrentQueue<int>();
        using var session = new BrowseSession(channels, 3, engine,
            ch => ch.Name == "A" ? $"http://a/v{Interlocked.Increment(ref aCalls)}" : $"http://{ch.Name.ToLowerInvariant()}",
            startTimeoutMs: 300, dwellMs: 70, frameIntervalMs: 8, failureCooldownMs: 200);
        session.Updated += u => updates.Enqueue(u);
        session.ActiveSlotChanged += i => activeChanges.Enqueue(i);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => engine.Loads.Count(l => l == "http://a/v2") >= 1);
        cts.Cancel();
        await task;

        var loads = engine.Loads.ToArray();
        CollectionAssert.AreEqual(new[] { "http://a/v1", "http://b", "http://c", "http://a/v2" }, loads.Take(4).ToArray());
        Assert.IsTrue(activeChanges.Take(4).SequenceEqual(new[] { 0, 1, 2, 0 }), "slots must start at 1 and wrap in order");
        Assert.AreEqual(-1, session.ActiveIndex, "cancellation must clear active slot");
        Assert.IsTrue(engine.Stops > 0, "cancellation must stop decoder");
        Assert.IsTrue(updates.Any(u => u.SlotIndex == 0 && u.State == BrowseSlotState.Live && u.Pixels != null));
        Assert.IsTrue(updates.Any(u => u.SlotIndex == 0 && u.State == BrowseSlotState.Frozen), "leaving a live slot freezes its last frame");
        Assert.IsFalse(updates.Any(u => u.State == BrowseSlotState.Frozen && u.Pixels != null), "freeze must not resend or clear pixels");
    }

    [TestMethod]
    public async Task FailedSlot_KeepsUnavailableState_TimesOutAndRespectsCooldown()
    {
        var engine = new FakeEngine { CanDecode = url => !url.Contains("bad") };
        var channels = new[] { Ch("good"), Ch("bad") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        using var session = new BrowseSession(channels, 2, engine, ch => ch.Name,
            startTimeoutMs: 45, dwellMs: 40, frameIntervalMs: 6, failureCooldownMs: 260);
        session.Updated += u => updates.Enqueue(u);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => updates.Any(u => u.SlotIndex == 1 && u.State == BrowseSlotState.Unavailable));
        // Next cycle must still visit only the ready slot and must not hammer the cooling one.
        await WaitUntil(() => engine.Loads.Count(l => l == "good") >= 2);
        Assert.AreEqual(1, engine.Loads.Count(l => l == "bad"), "failed slot must wait for its cooldown");
        Assert.IsTrue(updates.Any(u => u.SlotIndex == 0 && u.State == BrowseSlotState.Live));
        cts.Cancel();
        await task;

        var badUpdates = updates.Where(u => u.SlotIndex == 1).ToArray();
        var firstLoading = Array.FindIndex(badUpdates, u => u.State == BrowseSlotState.Loading);
        var firstFailed = Array.FindIndex(badUpdates, u => u.State == BrowseSlotState.Unavailable);
        Assert.IsTrue(firstLoading >= 0 && firstFailed > firstLoading, "slot goes loading -> unavailable on timeout");
        Assert.AreEqual(0, badUpdates.Skip(firstLoading).Count(u => u.Pixels != null), "failures must never overwrite previous pixels with blank data");
    }

    [TestMethod]
    public void ConfiguredGrid_KeepsEmptyPlaceholdersForMissingChannels()
    {
        var engine = new FakeEngine();
        using var session = new BrowseSession(new[] { Ch("one"), Ch("two") }, 9, engine, c => c.Name);
        Assert.AreEqual(9, session.SlotCount);
        Assert.AreEqual(2, session.ChannelCount);
        Assert.AreEqual("one", session.GetChannel(0)?.Name);
        Assert.IsNull(session.GetChannel(2));
        Assert.IsNull(session.GetChannel(8));
    }

    [TestMethod]
    public async Task DecodeFailureAfterFirstFrame_DoesNotClearTheLastGoodThumbnail()
    {
        var engine = new FakeEngine();
        int width = 24;
        engine.FrameWidth = () => width;
        engine.CanDecode = _ => width == 24;
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        using var session = new BrowseSession(new[] { Ch("one") }, 1, engine, c => c.Name,
            startTimeoutMs: 50, dwellMs: 180, frameIntervalMs: 8, failureCooldownMs: 40);
        session.Updated += u => updates.Enqueue(u);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));
        await WaitUntil(() => updates.Any(u => u.State == BrowseSlotState.Live));
        width = 22;
        await Task.Delay(70);
        cts.Cancel();
        await task;

        Assert.IsTrue(updates.Count(u => u.State == BrowseSlotState.Live) >= 1);
        Assert.IsTrue(updates.Where(u => u.State == BrowseSlotState.Frozen).All(u => u.Pixels == null),
            "leaving a slot must keep its thumbnail untouched");
        Assert.IsFalse(updates.Any(u => u.State == BrowseSlotState.Live && u.Pixels == null));
    }
}
