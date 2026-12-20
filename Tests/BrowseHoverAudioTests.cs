using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests;

[TestClass]
public class BrowseHoverAudioTests
{
    private sealed class FakeAudioEngine : IBrowsePreviewEngine
    {
        public readonly ConcurrentQueue<string> Events = new();
        public readonly ConcurrentQueue<string> Loads = new();
        public int Stops;
        public int Disposed;

        public void Load(string url)
        {
            Events.Enqueue("load:" + url);
            Loads.Enqueue(url);
        }

        public bool TryCaptureFrame(out MpvRawFrame? frame)
        {
            frame = null;
            return false;
        }

        public void Stop()
        {
            Interlocked.Increment(ref Stops);
            Events.Enqueue("stop");
        }

        public void Dispose()
        {
            Interlocked.Increment(ref Disposed);
            Events.Enqueue("dispose");
        }

        public void SetVolume(int volume) { }
        public void SetMuted(bool muted) { }
    }

    private static Channel Ch(string name) => new() { Id = name, Name = name };

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 2500)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) Assert.Fail("condition was not reached in time");
            await Task.Delay(5);
        }
    }

    [TestMethod]
    public async Task Hover_LoadsOnlyHoveredTile_AndLeavingTheTileSilencesIt()
    {
        var engine = new FakeAudioEngine();
        var a = Ch("A");
        var b = Ch("B");
        var resolverCalls = new ConcurrentQueue<Channel>();
        using var controller = new BrowseHoverAudioController(engine,
            ch => { resolverCalls.Enqueue(ch); return "http://" + ch.Name; }, 2, debounceMs: 0);
        controller.UpdateChannel(0, a);
        controller.UpdateChannel(1, b);

        await Task.Delay(40);
        Assert.AreEqual(0, engine.Loads.Count, "binding channels without hover must stay silent");
        Assert.AreEqual(0, resolverCalls.Count);

        controller.SetHoveredSlot(0);
        await WaitUntil(() => engine.Loads.Count == 1);
        CollectionAssert.AreEqual(new[] { "http://A" }, engine.Loads.ToArray());
        CollectionAssert.AreEqual(new[] { a }, resolverCalls.ToArray());

        controller.ClearHoveredSlot(1);
        await Task.Delay(40);
        Assert.AreEqual(0, Volatile.Read(ref engine.Stops), "leaving a different tile must not cut off the hovered one");
        CollectionAssert.AreEqual(new[] { "http://A" }, engine.Loads.ToArray());

        controller.ClearHoveredSlot(0);
        await WaitUntil(() => Volatile.Read(ref engine.Stops) >= 1);
        await Task.Delay(40);
        CollectionAssert.AreEqual(new[] { "http://A" }, engine.Loads.ToArray(), "only the hovered tile may ever be tuned");

        // Returning to a tile resumes its sound after having been silenced.
        controller.SetHoveredSlot(0);
        await WaitUntil(() => engine.Loads.Count == 2);
        CollectionAssert.AreEqual(new[] { "http://A", "http://A" }, engine.Loads.ToArray());
    }

    [TestMethod]
    public async Task SwitchingOrRebindingHoveredTile_StopsPreviousAudioBeforeLoadingLatest()
    {
        var engine = new FakeAudioEngine();
        var a = Ch("A");
        var b = Ch("B");
        var c = Ch("C");
        using var controller = new BrowseHoverAudioController(engine, ch => "http://" + ch.Name, 2, debounceMs: 0);
        controller.UpdateChannel(0, a);
        controller.UpdateChannel(1, b);
        controller.SetHoveredSlot(0);
        await WaitUntil(() => engine.Loads.Count == 1);

        // Moving to the second tile must silence A first, then tune B.
        controller.SetHoveredSlot(1);
        await WaitUntil(() => engine.Loads.Count == 2);
        var events = engine.Events.ToArray();
        int stopBeforeSwitch = Array.IndexOf(events, "stop");
        int loadB = Array.IndexOf(events, "load:http://B");
        Assert.IsTrue(stopBeforeSwitch >= 0 && loadB > stopBeforeSwitch, "old hover sound must stop before the new channel loads");

        // Rotation can rebind a visible tile while the pointer stays on it.
        controller.UpdateChannel(1, c);
        await WaitUntil(() => engine.Loads.Count == 3);
        events = engine.Events.ToArray();
        int stopBeforeRebind = Array.IndexOf(events, "stop", stopBeforeSwitch + 1);
        int loadC = Array.IndexOf(events, "load:http://C");
        Assert.IsTrue(stopBeforeRebind >= 0 && loadC > stopBeforeRebind, "rebinding the hovered tile must stop the previous channel first");
        CollectionAssert.AreEqual(new[] { "http://A", "http://B", "http://C" }, engine.Loads.ToArray());

        // A non-hovered tile changing channel must not tune anything.
        controller.UpdateChannel(0, b);
        await Task.Delay(40);
        CollectionAssert.AreEqual(new[] { "http://A", "http://B", "http://C" }, engine.Loads.ToArray());

        // Clearing the hovered tile's binding silences it immediately.
        controller.UpdateChannel(1, null);
        await WaitUntil(() => Volatile.Read(ref engine.Stops) >= 3);
        await Task.Delay(40);
        CollectionAssert.AreEqual(new[] { "http://A", "http://B", "http://C" }, engine.Loads.ToArray());
    }

    [TestMethod]
    public async Task RapidPointerMovement_LoadsOnlyTheFinalHoveredTile()
    {
        var engine = new FakeAudioEngine();
        var a = Ch("A");
        var b = Ch("B");
        var c = Ch("C");
        using var controller = new BrowseHoverAudioController(engine, ch => "http://" + ch.Name, 3, debounceMs: 300);
        controller.UpdateChannel(0, a);
        controller.UpdateChannel(1, b);
        controller.UpdateChannel(2, c);

        controller.SetHoveredSlot(0);
        await Task.Delay(30);
        controller.SetHoveredSlot(1);
        await Task.Delay(30);
        controller.SetHoveredSlot(2);
        await WaitUntil(() => engine.Loads.Count >= 1);
        await Task.Delay(60);

        CollectionAssert.AreEqual(new[] { "http://C" }, engine.Loads.ToArray(), "crossing tiles must not tune every intermediate channel");
        Assert.AreEqual(0, Volatile.Read(ref engine.Stops), "nothing was audible yet, so no decoder needed stopping");
    }

    [TestMethod]
    public async Task EmptyOrUnresolvableChannel_StaysSilent_AndDisposeReleasesAudioDecoder()
    {
        var engine = new FakeAudioEngine();
        var a = Ch("A");
        var b = Ch("B");
        int attempts = 0;
        using var controller = new BrowseHoverAudioController(engine,
            ch =>
            {
                Interlocked.Increment(ref attempts);
                return ch.Name == "A" ? null : "http://" + ch.Name;
            }, 2, debounceMs: 0);
        controller.UpdateChannel(0, a);
        controller.UpdateChannel(1, b);

        controller.SetHoveredSlot(0);
        await WaitUntil(() => Volatile.Read(ref attempts) >= 1);
        await Task.Delay(40);
        Assert.AreEqual(0, engine.Loads.Count, "an unresolved URL must never reach the decoder");
        Assert.AreEqual(1, Volatile.Read(ref attempts), "an unchanged failing tile must not retry in a tight loop");

        controller.SetHoveredSlot(1);
        await WaitUntil(() => engine.Loads.Count == 1);
        CollectionAssert.AreEqual(new[] { "http://B" }, engine.Loads.ToArray());

        controller.Dispose();
        controller.Dispose();
        Assert.IsTrue(Volatile.Read(ref engine.Stops) >= 1, "dispose must stop playback");
        Assert.AreEqual(1, Volatile.Read(ref engine.Disposed), "dispose must release the dedicated audio decoder");
        Assert.AreEqual(1, Volatile.Read(ref engine.Disposed), "double dispose must be harmless");
        CollectionAssert.AreEqual(new[] { "http://B" }, engine.Loads.ToArray());
    }

    [TestMethod]
    public async Task HoverAudio_DucksRotationBeforeLoad_AndRestoresItAfterLeaving()
    {
        var engine = new FakeAudioEngine();
        using var controller = new BrowseHoverAudioController(engine,
            ch => "http://" + ch.Name, 2, debounceMs: 0,
            onAudibleChanged: audible => engine.Events.Enqueue(audible ? "rotation-muted" : "rotation-unmuted"));
        controller.UpdateChannel(0, Ch("A"));
        controller.UpdateChannel(1, Ch("B"));

        await Task.Delay(30);
        Assert.AreEqual(0, engine.Events.Count, "the rotation must stay audible until a hover decoder really loads");

        controller.SetHoveredSlot(1);
        await WaitUntil(() => engine.Loads.Count == 1);
        CollectionAssert.AreEqual(new[] { "rotation-muted", "load:http://B" }, engine.Events.ToArray(),
            "the rotation decoder must be ducked before the hover channel starts");

        controller.ClearHoveredSlot(1);
        await WaitUntil(() => engine.Events.Contains("rotation-unmuted"));
        var events = engine.Events.ToArray();
        Assert.IsTrue(Array.IndexOf(events, "stop") < Array.IndexOf(events, "rotation-unmuted"),
            "hover sound must stop before the rotation channel becomes audible again");

        controller.ClearHoveredSlot(1);
        await Task.Delay(30);
        Assert.AreEqual(1, engine.Events.Count(e => e == "rotation-unmuted"), "duplicate leave events must not toggle volume repeatedly");
    }
}
