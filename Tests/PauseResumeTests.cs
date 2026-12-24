using LibmpvIptvClient.Architecture.Application.Player;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PauseResumeTests
    {
        [TestMethod]
        public void ShortPause_NeverArmsGuard()
        {
            Assert.IsFalse(PlaybackResumeRules.ShouldArmGuard(0));
            Assert.IsFalse(PlaybackResumeRules.ShouldArmGuard(4.9));
            Assert.IsTrue(PlaybackResumeRules.ShouldArmGuard(5.0));
            Assert.IsFalse(PlaybackResumeRules.ShouldRebuildImmediately(14.9));
            Assert.IsTrue(PlaybackResumeRules.ShouldRebuildImmediately(15.0));
        }

        [TestMethod]
        public void LongPause_StreamBufferedWhilePaused_IsNotRebuiltEagerly()
        {
            // VOD keeps buffering in the background while paused, so a long pause must go through
            // the guard instead of reloading (and showing the buffering page) on resume.
            Assert.IsFalse(PlaybackResumeRules.ShouldRebuildImmediately(30, bufferedWhilePaused: true));
            Assert.IsFalse(PlaybackResumeRules.ShouldRebuildImmediately(600, bufferedWhilePaused: true));
            Assert.IsTrue(PlaybackResumeRules.ShouldRebuildImmediately(30, bufferedWhilePaused: false));
            Assert.IsTrue(PlaybackResumeRules.PausedReadaheadSeconds >= 600);
        }

        [TestMethod]
        public void Decide_StreamsShowingProgressOrBytes_StopGuarding()
        {
            Assert.AreEqual(PlaybackResumeAction.None, PlaybackResumeRules.Decide(
                elapsedSinceResume: 0.5, userPaused: false, sameStream: true, alreadyRebuilt: false,
                positionAdvanced: true, inputRateBytesPerSec: 0, eofReached: false, idleActive: false));
            Assert.AreEqual(PlaybackResumeAction.None, PlaybackResumeRules.Decide(
                elapsedSinceResume: 1.0, userPaused: false, sameStream: true, alreadyRebuilt: false,
                positionAdvanced: false, inputRateBytesPerSec: 4096, eofReached: false, idleActive: false));
        }

        [TestMethod]
        public void Decide_DeadStreamAfterGrace_RebuildsOnce()
        {
            Assert.AreEqual(PlaybackResumeAction.Wait, PlaybackResumeRules.Decide(
                elapsedSinceResume: 1.5, userPaused: false, sameStream: true, alreadyRebuilt: false,
                positionAdvanced: false, inputRateBytesPerSec: 0, eofReached: false, idleActive: false));
            Assert.AreEqual(PlaybackResumeAction.Rebuild, PlaybackResumeRules.Decide(
                elapsedSinceResume: 3.0, userPaused: false, sameStream: true, alreadyRebuilt: false,
                positionAdvanced: false, inputRateBytesPerSec: null, eofReached: false, idleActive: false));
            Assert.AreEqual(PlaybackResumeAction.None, PlaybackResumeRules.Decide(
                elapsedSinceResume: 5.0, userPaused: false, sameStream: true, alreadyRebuilt: true,
                positionAdvanced: false, inputRateBytesPerSec: 0, eofReached: false, idleActive: false));
        }

        [TestMethod]
        public void Decide_EofOrIdle_RebuildsWithoutGrace()
        {
            Assert.AreEqual(PlaybackResumeAction.Rebuild, PlaybackResumeRules.Decide(
                elapsedSinceResume: 0.5, userPaused: false, sameStream: true, alreadyRebuilt: false,
                positionAdvanced: false, inputRateBytesPerSec: 0, eofReached: true, idleActive: false));
            Assert.AreEqual(PlaybackResumeAction.Rebuild, PlaybackResumeRules.Decide(
                elapsedSinceResume: 0.5, userPaused: false, sameStream: true, alreadyRebuilt: false,
                positionAdvanced: false, inputRateBytesPerSec: 0, eofReached: false, idleActive: true));
        }

        [TestMethod]
        public void Decide_PausedAgainOrStreamChanged_CancelsGuard()
        {
            Assert.AreEqual(PlaybackResumeAction.None, PlaybackResumeRules.Decide(
                elapsedSinceResume: 4.0, userPaused: true, sameStream: true, alreadyRebuilt: false,
                positionAdvanced: false, inputRateBytesPerSec: 0, eofReached: false, idleActive: false));
            Assert.AreEqual(PlaybackResumeAction.None, PlaybackResumeRules.Decide(
                elapsedSinceResume: 4.0, userPaused: false, sameStream: false, alreadyRebuilt: false,
                positionAdvanced: false, inputRateBytesPerSec: 0, eofReached: false, idleActive: false));
        }
    }
}
