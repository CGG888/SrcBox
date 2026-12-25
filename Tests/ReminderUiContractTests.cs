using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ReminderUiContractTests
    {
        [TestMethod]
        public void Success_NoPlayButton_Present()
        {
            WpfTestHost.Invoke(() =>
            {
                var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, false);
                win.Show();
                var playBtn = (System.Windows.Controls.Button)win.FindName("BtnPlay");
                Assert.AreEqual(System.Windows.Visibility.Collapsed, playBtn.Visibility);
                win.Close();
            });
        }

        [TestMethod]
        public void Due_PlayButton_Visible()
        {
            WpfTestHost.Invoke(() =>
            {
                var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, true);
                win.Show();
                var playBtn = (System.Windows.Controls.Button)win.FindName("BtnPlay");
                Assert.AreEqual(System.Windows.Visibility.Visible, playBtn.Visibility);
                win.Close();
            });
        }

        [TestMethod]
        public void Countdown_Label_Format()
        {
            WpfTestHost.Invoke(() =>
            {
                var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, false);
                var tb = (System.Windows.Controls.TextBlock)win.FindName("TxtCountdown");
                Assert.IsTrue(tb.Text.Contains("剩余"));
                win.Close();
            });
        }

        [TestMethod]
        public void CountdownAutoplay_IsNotDismissedByInformationalAutoHide()
        {
            WpfTestHost.Invoke(() =>
            {
                var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, true, null, null, true, "default", 3, ReminderToastTaskKind.Autoplay);
                win.EnableCountdownAutoplay();

                Assert.IsTrue(win.IsCountdownAutoplayArmed);
                Assert.AreEqual(System.Windows.Visibility.Visible,
                    ((System.Windows.Controls.TextBlock)win.FindName("TxtCountdown")).Visibility);
                win.Close();
            });
        }

        [TestMethod]
        public void ZeroCountdownAutoplay_StartsImmediatelyInsteadOfUsingDefaultDelay()
        {
            WpfTestHost.Invoke(() =>
            {
                var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, true, null, null, true, "default", 0, ReminderToastTaskKind.Autoplay);
                win.EnableCountdownAutoplay();
                win.Show();
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.AreEqual(0, win.RemainingSeconds);
                Assert.IsTrue(win.IsAutoplayCompleted);
                Assert.IsFalse(win.IsCountdownAutoplayArmed);
                win.Close();
            });
        }

        [TestMethod]
        public void RecordingReminder_RemainsInformationalAutoHide()
        {
            WpfTestHost.Invoke(() =>
            {
                var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, true, null, null, true, "default", 3, ReminderToastTaskKind.RecordFront);
                win.EnableAutoPlayManualClose();

                Assert.IsFalse(win.IsCountdownAutoplayArmed);
                win.Close();
            });
        }

        [TestMethod]
        public void AutoplayAppointment_UsesPlaybackCopyAndHidesPlayAction()
        {
            WpfTestHost.Invoke(() =>
            {
                var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, true, null, null,
                    true, "default", 8, ReminderToastTaskKind.Autoplay);
                win.EnableCountdownAutoplay();

                Assert.AreEqual(ReminderToastTaskKind.Autoplay, win.TaskKind);
                Assert.AreEqual("Reminder_Autoplay", win.StatusResourceKey);
                Assert.AreEqual(
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("Reminder_Autoplay", "自动播放"),
                    ((System.Windows.Controls.TextBlock)win.FindName("TxtStatus")).Text);
                Assert.AreEqual(System.Windows.Visibility.Collapsed,
                    ((System.Windows.Controls.Button)win.FindName("BtnPlay")).Visibility);
                Assert.IsTrue(win.IsCountdownAutoplayArmed);
                win.Close();
            });
        }

        [TestMethod]
        public void RecordingAppointment_StatusMatchesRequestedRecorder()
        {
            WpfTestHost.Invoke(() =>
            {
                foreach (var item in new[]
                {
                    (Kind: ReminderToastTaskKind.RecordFront, Key: "Recording_StartFront", Fallback: "开始前台录制"),
                    (Kind: ReminderToastTaskKind.RecordBack, Key: "Recording_StartBack", Fallback: "开始后台录制")
                })
                {
                    var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, true, null, null,
                        true, "default", 0, item.Kind);
                    Assert.AreEqual(item.Kind, win.TaskKind);
                    Assert.AreEqual(item.Key, win.StatusResourceKey);
                    Assert.AreEqual(
                        LibmpvIptvClient.Helpers.ResxLocalizer.Get(item.Key, item.Fallback),
                        ((System.Windows.Controls.TextBlock)win.FindName("TxtStatus")).Text);
                    Assert.AreEqual(System.Windows.Visibility.Collapsed,
                        ((System.Windows.Controls.Button)win.FindName("BtnPlay")).Visibility);
                    win.Close();
                }
            });
        }

        [TestMethod]
        public void ProgramNotice_UsesBroadcastCopyInsteadOfRecordingCopy()
        {
            WpfTestHost.Invoke(() =>
            {
                var win = new ReminderToastWindow("", "", "p", DateTime.Now, null, true);

                Assert.AreEqual(ReminderToastTaskKind.Notice, win.TaskKind);
                Assert.AreEqual("Reminder_Status_Start", win.StatusResourceKey);
                Assert.AreEqual(
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("Reminder_Status_Start", "节目开播"),
                    ((System.Windows.Controls.TextBlock)win.FindName("TxtStatus")).Text);
                Assert.AreEqual(
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_PlayNow", "立即播放"),
                    ((System.Windows.Controls.Button)win.FindName("BtnPlay")).Content);
                win.Close();
            });
        }

        [TestMethod]
        public void RecordingToastType_FollowsTheScheduledRecorderType()
        {
            Assert.AreEqual(ReminderToastTaskKind.RecordFront, ToastService.ResolveRecordingToastTaskKind("front"));
            Assert.AreEqual(ReminderToastTaskKind.RecordBack, ToastService.ResolveRecordingToastTaskKind(" BACK "));
            Assert.AreEqual(ReminderToastTaskKind.Notice, ToastService.ResolveRecordingToastTaskKind("unknown"));
        }
    }
}
