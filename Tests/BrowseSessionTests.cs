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
        public void SetVolume(int volume) { }
        public void SetMuted(bool muted) { }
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
    public async Task Rotation_WalksWholePlaylist_AndRecyclesTilesInOrder()
    {
        var engine = new FakeEngine();
        var channels = new[] { Ch("a"), Ch("b"), Ch("c"), Ch("d"), Ch("e") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        var activeChanges = new ConcurrentQueue<int>();
        using var session = new BrowseSession(channels, 3, engine, ch => "http://" + ch.Name,
            startTimeoutMs: 300, dwellMs: 60, frameIntervalMs: 6, failureCooldownMs: 200);
        Assert.AreEqual(3, session.SlotCount);
        Assert.AreEqual(5, session.ChannelCount);
        session.Updated += u => updates.Enqueue(u);
        session.ActiveSlotChanged += i => activeChanges.Enqueue(i);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => engine.Loads.Count(l => l == "http://a") >= 2);
        cts.Cancel();
        await task;

        CollectionAssert.AreEqual(
            new[] { "http://a", "http://b", "http://c", "http://d", "http://e", "http://a" },
            engine.Loads.Take(6).ToArray(),
            "browse must advance past the visible grid to the end of the playlist before wrapping");
        Assert.IsTrue(activeChanges.Take(6).SequenceEqual(new[] { 0, 1, 2, 0, 1, 2 }),
            "recycled tiles must be visited in order");

        var firstSixLoads = updates.Where(u => u.State == BrowseSlotState.Loading).Take(6).ToArray();
        CollectionAssert.AreEqual(
            new[] { "a", "b", "c", "d", "e", "a" },
            firstSixLoads.Select(u => u.Channel?.Name).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 0 }, firstSixLoads.Select(u => u.PlaylistIndex).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 1, 2 }, firstSixLoads.Select(u => u.SlotIndex).ToArray());
        Assert.IsTrue(firstSixLoads.All(u => u.PlaylistCount == 5));

        // The session's binding must match the latest tile mapping even after cells are reused.
        foreach (var slot in new[] { 0, 1, 2 })
        {
            var latest = updates.Last(u => u.SlotIndex == slot && u.State == BrowseSlotState.Loading);
            Assert.AreSame(latest.Channel, session.GetChannel(slot));
        }
    }

    [TestMethod]
    public async Task FailedChannel_KeepsCooldownAcrossRecycledTiles_WhilePlaylistContinues()
    {
        var engine = new FakeEngine { CanDecode = url => !url.EndsWith("/b") };
        var channels = new[] { Ch("a"), Ch("b"), Ch("c"), Ch("d"), Ch("e") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        using var session = new BrowseSession(channels, 3, engine, ch => "http://" + ch.Name,
            startTimeoutMs: 35, dwellMs: 24, frameIntervalMs: 5, failureCooldownMs: 220);
        session.Updated += u => updates.Enqueue(u);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => engine.Loads.Count(l => l == "http://b") >= 2);
        cts.Cancel();
        await task;

        CollectionAssert.AreEqual(
            new[] { "http://a", "http://b", "http://c", "http://d", "http://e" },
            engine.Loads.Take(5).ToArray(),
            "a cooling channel must be skipped without restarting the rotation");
        Assert.IsTrue(updates.Any(u => u.Channel?.Name == "b" && u.State == BrowseSlotState.Unavailable),
            "the failed channel must be shown as unavailable in its tile");
        Assert.IsTrue(updates.Any(u => u.SlotIndex == 1 && u.Channel?.Name == "e" && u.State == BrowseSlotState.Loading),
            "the same tile must later be allowed to show the next channel");
        Assert.IsTrue(updates.Where(u => u.Channel?.Name == "b").All(u => u.State != BrowseSlotState.Live && u.Pixels == null));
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

    [TestMethod]
    public async Task LiveWall_AllVisibleTilesDecodeIndependently_AndWalkTheWholePlaylist()
    {
        var engines = new[] { new FakeEngine(), new FakeEngine(), new FakeEngine() };
        var channels = new[] { Ch("a"), Ch("b"), Ch("c"), Ch("d"), Ch("e") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        using var session = new BrowseLiveWallSession(channels, 3, engines.Cast<IBrowsePreviewEngine>().ToList(),
            ch => "http://" + ch.Name, startTimeoutMs: 300, dwellMs: 80, frameIntervalMs: 6, failureCooldownMs: 200);
        session.Updated += u => updates.Enqueue(u);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => engines.All(e => e.Loads.Count >= 2));
        cts.Cancel();
        await task;

        Assert.AreEqual(3, session.ActiveEngineCount);
        CollectionAssert.AreEqual(new[] { "http://a", "http://b", "http://c" }, engines.Select(e => e.Loads.First()).ToArray(),
            "each visible tile must start on its own channel");
        Assert.IsTrue(engines.All(e => e.Loads.Count >= 2), "every live tile must advance independently without waiting for the others");
        Assert.AreEqual(5, engines.SelectMany(e => e.Loads.Take(2)).Distinct().Count(), "the lanes together must cover every channel");
        for (int slot = 0; slot < 3; slot++)
        {
            Assert.IsTrue(updates.Any(u => u.SlotIndex == slot && u.State == BrowseSlotState.Live && u.Pixels != null));
            Assert.IsTrue(updates.Any(u => u.SlotIndex == slot && u.State == BrowseSlotState.Loading &&
                u.Channel?.Name == new[] { "d", "e", "a" }[slot]),
                $"tile {slot + 1} must advance from its own channel to the next channel on its lane");
        }
        Assert.IsFalse(updates.Any(u => u.State == BrowseSlotState.Frozen), "live wall tiles never freeze while rotating");
    }

    [TestMethod]
    public void LiveWall_KeepsEmptySlots_WhenPlaylistIsSmallerThanGrid()
    {
        var engines = new[] { new FakeEngine(), new FakeEngine() };
        using var session = new BrowseLiveWallSession(new[] { Ch("one"), Ch("two") }, 9, engines.Cast<IBrowsePreviewEngine>().ToList(), c => c.Name);
        Assert.AreEqual(9, session.SlotCount);
        Assert.AreEqual(2, session.ChannelCount);
        Assert.AreEqual(2, session.ActiveEngineCount);
        Assert.AreEqual("one", session.GetChannel(0)?.Name);
        Assert.AreEqual("two", session.GetChannel(1)?.Name);
        Assert.IsNull(session.GetChannel(2));
        Assert.IsNull(session.GetChannel(8));
    }

    [TestMethod]
    public async Task LiveWall_SuggestsFallbackOnce_WhenEveryTileFailsBeforeAnyFrame()
    {
        var engines = new[] { new FakeEngine { CanDecode = _ => false }, new FakeEngine { CanDecode = _ => false } };
        int fallbackCalls = 0;
        var fallback = new TaskCompletionSource<bool>();
        using var session = new BrowseLiveWallSession(new[] { Ch("a"), Ch("b"), Ch("c") }, 2, engines.Cast<IBrowsePreviewEngine>().ToList(),
            ch => "http://" + ch.Name, startTimeoutMs: 30, dwellMs: 30, frameIntervalMs: 5, failureCooldownMs: 500);
        session.FallbackSuggested += () => { Interlocked.Increment(ref fallbackCalls); fallback.TrySetResult(true); };
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));
        await fallback.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(80);
        cts.Cancel();
        await task;

        Assert.AreEqual(1, fallbackCalls, "automatic fallback must be suggested only once");
        Assert.IsTrue(engines.All(e => e.Stops > 0), "cancellation must stop every preview decoder");
    }
}
