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
        public readonly int Id;
        public readonly ConcurrentQueue<string> Loads = new();
        private readonly ConcurrentQueue<string>? _sharedLoads;
        private readonly ConcurrentQueue<string>? _events;
        public Func<string, bool> CanLoad = _ => true;
        public bool ProvideSnapshot = true;
        public Action<FakeVideoEngine>? DisposedCallback;

        public FakeVideoEngine(ConcurrentQueue<string>? sharedLoads = null, ConcurrentQueue<string>? events = null, int id = 0)
        {
            Id = id;
            _sharedLoads = sharedLoads;
            _events = events;
        }

        public int PauseCalls;
        public int ResumeCalls;
        public int StopCalls;
        public int Disposed;
        public int SnapshotCalls;
        private volatile string? _url;
        private volatile bool _hasFrame;

        public void Load(string url)
        {
            _url = url;
            _hasFrame = CanLoad(url);
            Loads.Enqueue(url);
            _sharedLoads?.Enqueue(url);
            _events?.Enqueue($"{Id}:load:{url}");
        }

        public bool TryCaptureFrame(out MpvRawFrame? frame)
        {
            Interlocked.Increment(ref SnapshotCalls);
            _events?.Enqueue($"{Id}:snapshot");
            if (!ProvideSnapshot || !_hasFrame || _url == null)
            {
                frame = null;
                return false;
            }
            var pixels = new byte[2 * 2 * 4];
            pixels[0] = 0x10;
            pixels[5] = 0x20;
            frame = new MpvRawFrame { Pixels = pixels, Width = 2, Height = 2, Stride = 8 };
            return true;
        }

        public void Pause() => Interlocked.Increment(ref PauseCalls);
        public void Resume() { Interlocked.Increment(ref ResumeCalls); _hasFrame = _url != null && CanLoad(_url); }
        public void Stop()
        {
            Interlocked.Increment(ref StopCalls);
            _hasFrame = false;
            _events?.Enqueue($"{Id}:stop");
        }

        public void Dispose()
        {
            Interlocked.Increment(ref Disposed);
            _events?.Enqueue($"{Id}:dispose");
            DisposedCallback?.Invoke(this);
        }

        public BrowseVideoPlaybackStatus GetPlaybackStatus()
        {
            bool hasFrame = _hasFrame;
            return new BrowseVideoPlaybackStatus(hasFrame, false, false, !hasFrame);
        }
    }

    /// <summary>Tracks how many fake decoders exist at the same time and which slot asked for them.</summary>
    private sealed class EnginePool
    {
        private readonly ConcurrentQueue<string>? _events;
        private readonly Func<FakeVideoEngine, bool>? _configure;
        public readonly List<FakeVideoEngine> Created = new();
        public readonly List<int> Slots = new();
        public readonly ConcurrentQueue<string> SharedLoads = new();
        public int Live;
        public int MaxLive;
        public int OverlapViolations;
        private int _nextId;

        public EnginePool(ConcurrentQueue<string>? events = null, Func<FakeVideoEngine, bool>? configure = null)
        {
            _events = events;
            _configure = configure;
        }

        public IBrowseVideoPreviewEngine Create(int slot)
        {
            int id = Interlocked.Increment(ref _nextId);
            var engine = new FakeVideoEngine(SharedLoads, _events, id);
            if (_configure != null && _configure(engine)) engine.ProvideSnapshot = false;
            engine.DisposedCallback = _ => Interlocked.Decrement(ref Live);
            lock (Created)
            {
                Created.Add(engine);
                Slots.Add(slot);
            }
            _events?.Enqueue($"create:{id}");
            int live = Interlocked.Increment(ref Live);
            int max;
            while (live > (max = Volatile.Read(ref MaxLive)))
                Interlocked.CompareExchange(ref MaxLive, live, max);
            if (live > 1) Interlocked.Increment(ref OverlapViolations);
            return engine;
        }
    }

    private static Channel Ch(string name) => new() { Id = name, Name = name };

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) Assert.Fail("condition was not reached in time");
            await Task.Delay(5);
        }
    }

    [TestMethod]
    public async Task Rotation_KeepsOnlyOneDecoderAlive_AndFreezesBeforeReleasingIt()
    {
        var eventsLog = new ConcurrentQueue<string>();
        var pool = new EnginePool(eventsLog, _ => false);
        var channels = new[] { Ch("A"), Ch("B") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        var active = new ConcurrentQueue<int>();
        using var session = new BrowseVideoSession(channels, 2, pool.Create, ch => "http://" + ch.Name.ToLowerInvariant(),
            BrowsePlaybackMode.Thumbnails, startTimeoutMs: 300, dwellMs: 50, pollIntervalMs: 5, failureCooldownMs: 200);
        session.Updated += u =>
        {
            updates.Enqueue(u);
            eventsLog.Enqueue($"update:{u.SlotIndex}:{u.State}");
        };
        session.ActiveSlotChanged += i => active.Enqueue(i);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => pool.SharedLoads.Count >= 5);
        cts.Cancel();
        await task;

        Assert.IsTrue(session.IsVideoOutput);
        Assert.AreEqual(0, pool.OverlapViolations, "rotation must never have two preview decoders alive at the same time");
        Assert.IsTrue(pool.MaxLive <= 1, $"expected at most one live decoder, saw {pool.MaxLive}");
        CollectionAssert.AreEqual(new[] { "http://a", "http://b", "http://a", "http://b", "http://a" }, pool.SharedLoads.Take(5).ToArray());
        Assert.IsTrue(active.Take(3).SequenceEqual(new[] { 0, 1, 0 }), "rotation must activate tiles in playlist order");

        var seq = eventsLog.ToArray();
        int frozenIndex = Array.IndexOf(seq, "update:0:Frozen");
        int disposeIndex = Array.IndexOf(seq, "1:dispose");
        int nextCreateIndex = Array.IndexOf(seq, "create:2");
        Assert.IsTrue(frozenIndex >= 0 && disposeIndex >= 0 && nextCreateIndex >= 0, "expected a frozen update, a release, and a second decoder");
        Assert.IsTrue(Array.IndexOf(seq, "1:snapshot") < frozenIndex, "the tile must receive its snapshot before the decoder is released");
        Assert.IsTrue(frozenIndex < disposeIndex, "snapshot must be published before the leaving decoder is disposed");
        Assert.IsTrue(disposeIndex < nextCreateIndex, "the next channel's decoder must only start after the previous one was released");

        var liveUpdates = updates.Where(u => u.State == BrowseSlotState.Live).ToArray();
        Assert.IsTrue(liveUpdates.Length >= 2);
        Assert.IsTrue(liveUpdates.All(u => u.Pixels == null), "live tiles are rendered natively and carry no snapshot pixels");
        var frozenUpdates = updates.Where(u => u.State == BrowseSlotState.Frozen).ToArray();
        Assert.IsTrue(frozenUpdates.Length >= 3, "leaving a live tile freezes it with a captured frame");
        Assert.IsTrue(frozenUpdates.All(u => u.Pixels != null && u.FrameWidth == 2 && u.FrameHeight == 2 && u.Pixels!.Length == 16),
            "each frozen update must carry the captured snapshot so the tile stays visible after its decoder is gone");

        Assert.IsTrue(pool.Created.All(e => e.PauseCalls == 0), "a paused decoder would keep its backend connection and frame surface alive");
        Assert.IsTrue(pool.Created.All(e => e.Disposed == 1), "every decoder must be stopped and disposed after its turn");
        Assert.IsTrue(pool.Created.Take(4).All(e => e.SnapshotCalls == 1), "each completed channel turn captures exactly one leaving snapshot");
        Assert.AreEqual(0, Volatile.Read(ref pool.Live), "no decoder may outlive the session");
    }

    [TestMethod]
    public async Task Rotation_WithoutSnapshot_StillFreezesAndReleasesTheDecoder()
    {
        var pool = new EnginePool(configure: _ => true);
        var channels = new[] { Ch("A"), Ch("B") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        using var session = new BrowseVideoSession(channels, 2, pool.Create, ch => "http://" + ch.Name,
            BrowsePlaybackMode.Thumbnails, startTimeoutMs: 300, dwellMs: 40, pollIntervalMs: 5, failureCooldownMs: 200);
        session.Updated += u => updates.Enqueue(u);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => pool.SharedLoads.Count >= 3);
        cts.Cancel();
        await task;

        Assert.AreEqual(0, pool.OverlapViolations);
        Assert.IsTrue(pool.Created.All(e => e.PauseCalls == 0 && e.Disposed == 1));
        Assert.IsTrue(pool.Created.Any(e => e.SnapshotCalls >= 1), "the freeze step must still attempt a snapshot");
        var frozen = updates.Where(u => u.State == BrowseSlotState.Frozen).ToArray();
        Assert.IsTrue(frozen.Length >= 2);
        Assert.IsTrue(frozen.All(u => u.Pixels == null), "without a captured frame the tile is frozen without pixels but still released");
    }

    [TestMethod]
    public async Task Rotation_WhenEveryChannelFails_SuggestsFallbackExactlyOnce()
    {
        var pool = new EnginePool(configure: e => { e.CanLoad = _ => false; return false; });
        var channels = new[] { Ch("A"), Ch("B") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        int fallback = 0;
        using var session = new BrowseVideoSession(channels, 2, pool.Create, ch => "http://" + ch.Name,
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
        Assert.AreEqual(0, pool.OverlapViolations, "failed decoders are released before the next channel is tried");
        Assert.IsTrue(pool.Created.All(e => e.PauseCalls == 0 && e.SnapshotCalls == 0 && e.Disposed == 1));
        Assert.AreEqual(0, Volatile.Read(ref pool.Live));
    }

    [TestMethod]
    public async Task Rotation_WhenPlaylistExceedsGrid_RecyclesTilesInOrder()
    {
        var pool = new EnginePool();
        var channels = new[] { Ch("A"), Ch("B"), Ch("C") };
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        var active = new ConcurrentQueue<int>();
        using var session = new BrowseVideoSession(channels, 2, pool.Create, ch => "http://" + ch.Name.ToLowerInvariant(),
            BrowsePlaybackMode.Thumbnails, startTimeoutMs: 300, dwellMs: 30, pollIntervalMs: 5, failureCooldownMs: 500);
        session.Updated += u => updates.Enqueue(u);
        session.ActiveSlotChanged += i => active.Enqueue(i);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => pool.SharedLoads.Count >= 5);
        cts.Cancel();
        await task;

        CollectionAssert.AreEqual(new[] { "http://a", "http://b", "http://c", "http://a", "http://b" }, pool.SharedLoads.Take(5).ToArray());
        Assert.IsTrue(active.Take(5).SequenceEqual(new[] { 0, 1, 0, 1, 0 }), "cells must be recycled in order across the playlist");
        Assert.AreEqual(0, pool.OverlapViolations);
        Assert.IsTrue(pool.Created.All(e => e.PauseCalls == 0 && e.Disposed == 1));
        var slot0Channels = updates.Where(u => u.SlotIndex == 0 && u.State == BrowseSlotState.Frozen && u.Pixels != null)
            .Select(u => u.Channel?.Name).Distinct().ToArray();
        CollectionAssert.AreEquivalent(new[] { "A", "C" }, slot0Channels, "tile 1 must show snapshots of both channels it displayed");
    }

    [TestMethod]
    public async Task LiveWall_EveryTilePlaysItsOwnVideoOutput_WithoutFreezing()
    {
        var created = new FakeVideoEngine?[3];
        var pool = new EnginePool();
        IBrowseVideoPreviewEngine CreateForSlot(int slot)
        {
            var engine = (FakeVideoEngine)pool.Create(slot);
            created[slot] = engine;
            return engine;
        }
        var channels = Enumerable.Range(0, 5).Select(i => Ch("c" + i)).ToArray();
        var updates = new ConcurrentQueue<BrowseSlotUpdate>();
        int fallback = 0;
        using var session = new BrowseVideoSession(channels, 3, CreateForSlot, ch => "http://" + ch.Name,
            BrowsePlaybackMode.LiveWall, startTimeoutMs: 300, dwellMs: 50, pollIntervalMs: 5, failureCooldownMs: 200);
        session.Updated += u => updates.Enqueue(u);
        session.FallbackSuggested += () => Interlocked.Increment(ref fallback);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => created.All(e => e != null && e.Loads.Count >= 2));
        cts.Cancel();
        await task;

        Assert.IsTrue(created.All(e => e!.Loads.Count >= 2), "every tile keeps rotating independently");
        for (int slot = 0; slot < 3; slot++)
        {
            int captured = slot;
            Assert.IsTrue(updates.Any(u => u.SlotIndex == captured && u.State == BrowseSlotState.Live), $"tile {slot} went live");
        }
        Assert.IsFalse(updates.Any(u => u.State == BrowseSlotState.Frozen), "live wall tiles never freeze while rotating");
        Assert.AreEqual(0, fallback);
        Assert.AreEqual(3, pool.Created.Count, "live wall keeps one decoder per tile");
        Assert.IsTrue(created.All(e => e!.PauseCalls == 0 && e.SnapshotCalls == 0 && e.Disposed == 1),
            "live wall never snapshots or pauses tiles, and releases every decoder on exit");
        Assert.AreEqual(0, Volatile.Read(ref pool.Live));
    }

    [TestMethod]
    public async Task LiveWall_WhenNoTileProducesAFrame_SuggestsFallbackOnce()
    {
        var pool = new EnginePool(configure: e => { e.CanLoad = _ => false; return false; });
        var channels = new[] { Ch("A"), Ch("B") };
        int fallback = 0;
        using var session = new BrowseVideoSession(channels, 2, pool.Create, ch => "http://" + ch.Name,
            BrowsePlaybackMode.LiveWall, startTimeoutMs: 30, dwellMs: 40, pollIntervalMs: 5, failureCooldownMs: 5000);
        session.FallbackSuggested += () => Interlocked.Increment(ref fallback);
        using var cts = new CancellationTokenSource();
        var task = Task.Run(() => session.RunAsync(cts.Token));

        await WaitUntil(() => fallback >= 1);
        await Task.Delay(100);
        cts.Cancel();
        await task;

        Assert.AreEqual(1, fallback);
        Assert.IsTrue(pool.Created.All(e => e.Disposed == 1 && e.SnapshotCalls == 0));
        Assert.AreEqual(0, Volatile.Read(ref pool.Live));
    }

    [TestMethod]
    public void Constructor_RequiresEngineFactory_AndCreatesEnginesLazily()
    {
        var channels = new[] { Ch("A"), Ch("B"), Ch("C") };
        Assert.ThrowsException<ArgumentNullException>(() =>
            new BrowseVideoSession(channels, 3, null!, ch => "http://" + ch.Name));

        int created = 0;
        using var session = new BrowseVideoSession(channels, 3, _ =>
        {
            created++;
            return new FakeVideoEngine();
        }, ch => "http://" + ch.Name);
        Assert.AreEqual(0, created, "engines must only be created when a tile starts playing a channel");
        Assert.AreEqual(3, session.SlotCount);
    }
}
