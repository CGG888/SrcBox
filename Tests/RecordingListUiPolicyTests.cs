using System;
using System.Linq;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class RecordingListUiPolicyTests
    {
        static readonly DateTime Now = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        static ScheduledReminder Reminder(string id, DateTime start, bool completed = false, bool enabled = true, bool selected = false)
            => new ScheduledReminder
            {
                Id = id,
                StartAtUtc = start,
                Completed = completed,
                Enabled = enabled,
                Selected = selected
            };

        [TestMethod]
        public void ReminderFilter_KeepsPendingOverdueItemsAndSortsByStart()
        {
            var overdue = Reminder("overdue", Now.AddMinutes(-10));
            var futureCompleted = Reminder("future-completed", Now.AddMinutes(5), completed: true);
            var next = Reminder("next", Now.AddMinutes(20));
            var oldCompleted = Reminder("old-completed", Now.AddHours(-2), completed: true);

            var pending = ReminderListPolicy.FilterAndSort(new[] { next, oldCompleted, futureCompleted, overdue }, true, Now);

            CollectionAssert.AreEqual(new[] { "overdue", "future-completed", "next" }, pending.Select(x => x.Id).ToArray());
            var all = ReminderListPolicy.FilterAndSort(new[] { next, oldCompleted, futureCompleted, overdue }, false, Now);
            CollectionAssert.AreEqual(new[] { "old-completed", "overdue", "future-completed", "next" }, all.Select(x => x.Id).ToArray());
        }

        [TestMethod]
        public void ReminderDeletion_PrefersCheckedRowsAndOnlyTargetsVisibleItems()
        {
            var first = Reminder("first", Now);
            var checkedRow = Reminder("checked", Now.AddMinutes(1), selected: true);
            var hidden = Reminder("hidden", Now.AddMinutes(2), selected: true);
            var third = Reminder("third", Now.AddMinutes(3));

            var targets = ReminderListPolicy.ResolveDeletionTargets(new[] { first, checkedRow, third }, new[] { third, first, hidden });
            CollectionAssert.AreEqual(new[] { "checked" }, targets.Select(x => x.Id).ToArray());

            checkedRow.Selected = false;
            targets = ReminderListPolicy.ResolveDeletionTargets(new[] { first, checkedRow, third }, new[] { third, first, hidden, third });
            CollectionAssert.AreEquivalent(new[] { "first", "third" }, targets.Select(x => x.Id).ToArray());

            targets = ReminderListPolicy.ResolveDeletionTargets(new[] { first }, new[] { hidden });
            Assert.AreEqual(0, targets.Count);
        }

        [TestMethod]
        public void RecordingActions_FollowTheStatusTheManagerCanService()
        {
            foreach (ScheduledRecordingStatus status in Enum.GetValues(typeof(ScheduledRecordingStatus)))
            {
                var info = new ScheduledRecordingInfo { Status = status };
                Assert.AreEqual(status == ScheduledRecordingStatus.Recording, RecordingListPolicy.CanStop(info), $"Stop for {status}");
                Assert.AreEqual(status == ScheduledRecordingStatus.Waiting, RecordingListPolicy.CanCancel(info), $"Cancel for {status}");
                Assert.AreEqual(status is ScheduledRecordingStatus.Completed or ScheduledRecordingStatus.Failed or ScheduledRecordingStatus.Cancelled or ScheduledRecordingStatus.Stopped,
                    RecordingListPolicy.CanDelete(info), $"Delete for {status}");
                Assert.AreEqual(status is ScheduledRecordingStatus.Completed or ScheduledRecordingStatus.Stopped,
                    RecordingListPolicy.CanOpenFile(info), $"Open for {status}");
                Assert.IsTrue(RecordingListPolicy.MatchesStatusFilter(info, null));
                Assert.IsTrue(RecordingListPolicy.MatchesStatusFilter(info, status.ToString().ToLowerInvariant()));
                Assert.IsFalse(RecordingListPolicy.MatchesStatusFilter(info, "not-a-status"));
            }
        }

        [TestMethod]
        public void RecordingWindows_InitializeWithSharedResources()
        {
            WpfTestHost.Invoke(() =>
            {
                var app = System.Windows.Application.Current
                    ?? new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                foreach (var path in new[]
                {
                    "Resources/Colors.Dark.xaml",
                    "Styles/MenuStyles.xaml",
                    "Styles/RecordingUiStyles.xaml"
                })
                {
                    app!.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/SrcBox;component/{path}", UriKind.Absolute)
                    });
                }

                var start = new DateTime(2026, 12, 25, 20, 0, 0);
                void Initialize(string name, Func<System.Windows.Window> create)
                {
                    try
                    {
                        var window = create();
                        window.Show();
                        window.Close();
                    }
                    catch (Exception ex) { throw new InvalidOperationException($"{name} initialization failed: {ex}", ex); }
                }
                Initialize("RecordingList", () => new ScheduledRecordingListWindow());
                Initialize("ReminderDialog", () => new ReminderDialog("CCTV-1", "新闻联播", start));
                Initialize("ReminderList", () => new ReminderListWindow());
                Initialize("RecordModeDialog", () => new RecordModeDialog("CCTV-1", "新闻联播", start, start.AddHours(1)));
                Initialize("AutoPlayModeDialog", () => new AutoPlayModeDialog("window"));
            });
        }

        [TestMethod]
        public void RecordingListFilter_MatchesRefreshButtonAndUsesActionSpacing()
        {
            WpfTestHost.Invoke(() =>
            {
                var window = new ScheduledRecordingListWindow();
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    var filter = (System.Windows.Controls.ComboBox)window.FindName("CmbStatusFilter");
                    var refresh = (System.Windows.Controls.Button)window.FindName("BtnRefresh");

                    Assert.AreEqual(refresh.ActualWidth, filter.ActualWidth, 0.01, "Filter and refresh widths");
                    Assert.AreEqual(refresh.ActualHeight, filter.ActualHeight, 0.01, "Filter and refresh heights");
                    Assert.AreEqual(34, filter.ActualHeight, 0.01);
                    Assert.AreEqual(8, refresh.Margin.Left, 0.01, "Gap before refresh");

                    foreach (var name in new[] { "BtnStop", "BtnCancel", "BtnDelete", "BtnOpenFile" })
                    {
                        var action = (System.Windows.Controls.Button)window.FindName(name);
                        Assert.AreEqual(8, action.Margin.Right, 0.01, $"Action spacing for {name}");
                    }
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [TestMethod]
        public void RecordingComboBox_DropDownUsesTheActiveThemePalette()
        {
            WpfTestHost.Invoke(() =>
            {
                var app = System.Windows.Application.Current
                    ?? new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                if (app.TryFindResource("UiComboBox") is not System.Windows.Style)
                {
                    foreach (var path in new[]
                    {
                        "Resources/Colors.Dark.xaml",
                        "Styles/MenuStyles.xaml",
                        "Styles/RecordingUiStyles.xaml"
                    })
                    {
                        app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                        {
                            Source = new Uri($"pack://application:,,,/SrcBox;component/{path}", UriKind.Absolute)
                        });
                    }
                }

                var comboStyle = (System.Windows.Style)app.FindResource("UiComboBox");
                var setterProperties = comboStyle.Setters.OfType<System.Windows.Setter>().Select(x => x.Property).ToArray();
                Assert.IsTrue(setterProperties.Contains(System.Windows.Controls.ComboBox.TemplateProperty));
                Assert.IsTrue(setterProperties.Contains(System.Windows.Controls.ComboBox.ItemContainerStyleProperty));

                foreach (var theme in new[] { "Dark", "Light" })
                {
                    var palette = new System.Windows.ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/SrcBox;component/Resources/Colors.{theme}.xaml", UriKind.Absolute)
                    };
                    var combo = new System.Windows.Controls.ComboBox
                    {
                        Style = comboStyle,
                        ItemsSource = new[] { "one", "two" },
                        SelectedIndex = 0
                    };
                    var window = new System.Windows.Window
                    {
                        Content = combo,
                        Width = 240,
                        Height = 120,
                        ShowInTaskbar = false,
                        WindowStyle = System.Windows.WindowStyle.None
                    };
                    window.Resources.MergedDictionaries.Add(palette);
                    try
                    {
                        window.Show();
                        combo.ApplyTemplate();
                        var toggle = (System.Windows.Controls.Primitives.ToggleButton)combo.Template.FindName("ToggleButton", combo);
                        toggle.ApplyTemplate();
                        var surface = (System.Windows.Controls.Border)toggle.Template.FindName("Bd", toggle);
                        Assert.AreEqual(((System.Windows.Media.SolidColorBrush)palette["ChipButtonBackgroundBrush"]).Color,
                            ((System.Windows.Media.SolidColorBrush)surface.Background).Color, $"{theme} combo background");
                        Assert.AreEqual(((System.Windows.Media.SolidColorBrush)palette["TextPrimaryBrush"]).Color,
                            ((System.Windows.Media.SolidColorBrush)combo.Foreground).Color, $"{theme} combo text");

                        var popup = (System.Windows.Controls.Primitives.Popup)combo.Template.FindName("PART_Popup", combo);
                        var popupSurface = (System.Windows.Controls.Border)popup.Child;
                        Assert.AreEqual(((System.Windows.Media.SolidColorBrush)palette["CardBackgroundBrush"]).Color,
                            ((System.Windows.Media.SolidColorBrush)popupSurface.Background).Color, $"{theme} dropdown background");
                        Assert.AreEqual(((System.Windows.Media.SolidColorBrush)palette["BorderBrushCommon"]).Color,
                            ((System.Windows.Media.SolidColorBrush)popupSurface.BorderBrush).Color, $"{theme} dropdown border");
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            });
        }
    }
}
