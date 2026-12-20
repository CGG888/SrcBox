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
public class BrowseVideoSessionTests
{
    private sealed class FakeVideoEngine : IBrowseVideoPreviewEngine
    {
        public readonly ConcurrentQueue<string> Loads = new();
        private readonly ConcurrentQueue<string>? _sharedLoads;
        public Func<string, bool> CanLoad = _ => true;

        public FakeVideoEngine(ConcurrentQueue<string>? sharedLoads = null) => _sharedLoads = sharedLoads;
        public int PauseCalls;
        public int ResumeCalls;
        public int StopCalls;
        public int Disposed;
        private volatile string? _url;
        private volatile bool _hasFrame;

        public void Load(string url)
        {
            _url = url;
            _hasFrame = CanLoad(url);
            Loads.Enqueue(url);
            _sharedLoads?.Enqueue(url);
        }

        public bool TryCaptureFrame(out MpvRawFrame? frame)
        {
            frame = null;
            return false;
        }

        public void Pause() => Interlocked.Increment(ref PauseCalls);
        public void Resume() { Interlocked.Increment(ref ResumeCalls); _hasFrame = _url != null && CanLoad(_url); }
        public void Stop() { Interlocked.Increment(ref StopCalls); _hasFrame = false; }
        public void Dispose() => Interlocked.Increment(ref Disposed);

        public BrowseVideoPlaybackStatus GetPlaybackStatus()
        {
            bool hasFrame = _hasFrame;
            return new BrowseVideoPlaybackStatus(hasFrame, false, false, !hasFrame);
        }
    }

    private static Channel Ch(string name) => new() { Id = name, Name = name };

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) Assert.Fail("condition was not reached in time");
            await Task.Delay(5);
        }
    }

    [TestMethod]
    public async Task Rotation_PlaysThroughVideoOutput_PausesLeavingTile_AndNeverSendsPixels()
    {
        var shared = new ConcurrentQueue<string>();
        var engines = new[] { new FakeVideoEngine(shared), new FakeVideoEngine(shared) };
        var channels = new[] { Ch("A"), Ch("B") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        var active = new ConcurrentQueue<int>();
        using var session = new BrowseVideoSession(channels, 2, engines, ch => "http://" + ch.Name.ToLowerInvariant(),
            BrowsePlaybackMode.Thumbnails, startTimeoutMs: 300, dwellMs: 60, pollIntervalMs: 5, failureCooldownMs: 200);
        session.Updated += u => updates.Enqueue(u);
        session.ActiveSlotChanged += i => active.Enqueue(i);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => engines[0].Loads.Count >= 2);
        cts.Cancel();
        await task;

        Assert.IsTrue(session.IsVideoOutput);
        CollectionAssert.AreEqual(new[] { "http://a", "http://b", "http://a" }, shared.Take(3).ToArray());
        Assert.AreEqual("http://a", engines[0].Loads.First());
        Assert.AreEqual("http://b", engines[1].Loads.First());
        Assert.IsTrue(active.Take(3).SequenceEqual(new[] { 0, 1, 0 }), "rotation must activate tiles in playlist order");
        Assert.IsTrue(updates.Any(u => u.SlotIndex == 0 && u.State == BrowseSlotState.Live));
        Assert.IsTrue(updates.Any(u => u.SlotIndex == 1 && u.State == BrowseSlotState.Live));
        Assert.IsTrue(updates.Any(u => u.SlotIndex == 0 && u.State == BrowseSlotState.Frozen), "leaving a live tile freezes it");
        Assert.IsTrue(updates.All(u => u.Pixels == null), "video tiles present frames natively and never carry screenshot pixels");
        Assert.IsTrue(engines[0].PauseCalls >= 1, "leaving a live tile must pause its decoder to keep the last frame on screen");
        Assert.IsTrue(engines[0].ResumeCalls >= 1, "a paused tile must resume before loading its next channel");
    }

    [TestMethod]
    public async Task LiveWall_EveryTilePlaysItsOwnVideoOutput_WithoutFreezing()
    {
        var engines = Enumerable.Range(0, 3).Select(_ => new FakeVideoEngine()).ToArray();
        var channels = Enumerable.Range(0, 5).Select(i => Ch("c" + i)).ToArray();
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        int fallback = 0;
        using var session = new BrowseVideoSession(channels, 3, engines, ch => "http://" + ch.Name,
            BrowsePlaybackMode.LiveWall, startTimeoutMs: 300, dwellMs: 50, pollIntervalMs: 5, failureCooldownMs: 200);
        session.Updated += u => updates.Enqueue(u);
        session.FallbackSuggested += () => Interlocked.Increment(ref fallback);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => engines.All(e => e.Loads.Count >= 2));
        cts.Cancel();
        await task;

        Assert.IsTrue(engines.All(e => e.Loads.Count >= 2), "every tile keeps rotating independently");
        for (int slot = 0; slot < 3; slot++)
        {
            int captured = slot;
            Assert.IsTrue(updates.Any(u => u.SlotIndex == captured && u.State == BrowseSlotState.Live), $"tile {slot} went live");
        }
        Assert.IsFalse(updates.Any(u => u.State == BrowseSlotState.Frozen), "live wall tiles never freeze while rotating");
        Assert.AreEqual(0, fallback);
    }

    [TestMethod]
    public async Task Rotation_WhenEveryChannelFails_SuggestsFallbackExactlyOnce()
    {
        var engines = new[] { new FakeVideoEngine { CanLoad = _ => false }, new FakeVideoEngine { CanLoad = _ => false } };
        var channels = new[] { Ch("A"), Ch("B") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        int fallback = 0;
        using var session = new BrowseVideoSession(channels, 2, engines, ch => "http://" + ch.Name,
            BrowsePlaybackMode.Thumbnails, startTimeoutMs: 40, dwellMs: 40, pollIntervalMs: 5, failureCooldownMs: 5000);
        session.Updated += u => updates.Enqueue(u);
        session.FallbackSuggested += () => Interlocked.Increment(ref fallback);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => fallback >= 1);
        await Task.Delay(120);
        cts.Cancel();
        await task;

        Assert.AreEqual(1, fallback, "fallback must be suggested exactly once");
        Assert.AreEqual(2, updates.Count(u => u.State == BrowseSlotState.Unavailable));
        Assert.IsFalse(updates.Any(u => u.State == BrowseSlotState.Live));
    }

    [TestMethod]
    public async Task LiveWall_WhenNoTileProducesAFrame_SuggestsFallbackOnce()
    {
        var engines = Enumerable.Range(0, 2).Select(_ => new FakeVideoEngine { CanLoad = _ => false }).ToArray();
        var channels = new[] { Ch("A"), Ch("B") };
        int fallback = 0;
        using var session = new BrowseVideoSession(channels, 2, engines, ch => "http://" + ch.Name,
            BrowsePlaybackMode.LiveWall, startTimeoutMs: 30, dwellMs: 40, pollIntervalMs: 5, failureCooldownMs: 5000);
        session.FallbackSuggested += () => Interlocked.Increment(ref fallback);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => fallback >= 1);
        await Task.Delay(100);
        cts.Cancel();
        await task;

        Assert.AreEqual(1, fallback);
    }

    [TestMethod]
    public void Constructor_RequiresAnEngineForEveryVisibleTile()
    {
        var channels = new[] { Ch("A"), Ch("B"), Ch("C") };
        Assert.ThrowsException<ArgumentException>(() =>
            new BrowseVideoSession(channels, 3, new[] { new FakeVideoEngine() }, ch => "http://" + ch.Name));
    }
}
