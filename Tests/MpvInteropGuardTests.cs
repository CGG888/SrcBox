using System;
using LibmpvIptvClient;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Late timer callbacks or window teardown can reach the player after its native handle is gone.
    /// Every property/command entry point must become a harmless no-op instead of calling libmpv with 0.
    /// </summary>
    [TestClass]
    public class MpvInteropGuardTests
    {
        [TestMethod]
        public void BeforeCreate_AllPlayerCallsAreSafeNoOps()
        {
            using var mpv = new MpvInterop("test-guard");

            mpv.SetString("volume-gain", "6");
            mpv.SetOptionString("cache", "no");
            mpv.SetPropertyString("pause", "no");
            mpv.SetWid(IntPtr.Zero);
            mpv.Pause(true);
            mpv.SeekAbsolute(5);
            mpv.Command("stop");
            mpv.Stop();
            mpv.ApplyAudioSettings();
            mpv.LoadFile("http://example.test/live.m3u8");
            mpv.LoadWithPrefetch("http://example.test/live.m3u8", "http://example.test/next.m3u8");
            mpv.AnchorPrefetch("http://example.test/next.m3u8");

            Assert.IsNull(mpv.GetString("path"));
            Assert.IsNull(mpv.GetTimePos());
            Assert.IsNull(mpv.GetDuration());
            Assert.IsNull(mpv.GetPropertyString("path"));
        }

        [TestMethod]
        public void AfterDispose_LateCallbacksDoNotTouchTheReleasedHandle()
        {
            var mpv = new MpvInterop("test-guard");
            mpv.Create();
            mpv.Dispose();

            mpv.SetString("volume-gain", "6");
            mpv.SetOptionString("cache", "no");
            mpv.SetPropertyString("pause", "no");
            mpv.SetWid(IntPtr.Zero);
            mpv.SeekRelative(1);
            mpv.Command("stop");
            mpv.Pause(true);
            mpv.Stop();
            mpv.ApplyAudioSettings();
            mpv.LoadFile("http://example.test/live.m3u8");
            mpv.LoadWithPrefetch("http://example.test/live.m3u8", "http://example.test/next.m3u8");
            mpv.AnchorPrefetch("http://example.test/next.m3u8");
            mpv.Dispose(); // idempotent

            Assert.IsNull(mpv.GetString("path"));
            Assert.IsNull(mpv.GetTimePos());
            Assert.IsNull(mpv.GetPropertyString("path"));
            Assert.IsFalse(mpv.SwitchToPrefetchedNext("http://example.test/next.m3u8"));
        }
    }
}
