using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient
{
    public partial class ReminderListWindow : Window
    {
        public static event Action? RemindersChanged;
        public static void NotifyRemindersChanged() { try { RemindersChanged?.Invoke(); } catch { } }
        private ObservableCollection<ScheduledReminder> _items = new();
        private bool _isClosed;

        public ReminderListWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Closed += OnClosed;
            LoadData();
        }

        private void OnLoaded(object sender, EventArgs e)
        {
            try { Helpers.ThemeHelper.ApplyTitleBarByTheme(this); } catch { }
            RemindersChanged += OnRemindersChanged;
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            RemindersChanged -= OnRemindersChanged;
        }

        private void OnRemindersChanged()
        {
            try
            {
                if (!_isClosed) Dispatcher.Invoke(LoadData);
            }
            catch { }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try { Helpers.ThemeHelper.ApplyTitleBarByTheme(this); } catch { }
        }

        private static string Loc(string key, string fallback)
            => Helpers.ResxLocalizer.Get(key, fallback);

        private void SetFeedback(string key, string fallback, bool isError = false, params object[] args)
        {
            var format = Loc(key, fallback);
            TxtFeedback.Text = args.Length > 0 ? string.Format(format, args) : format;
            TxtFeedback.Foreground = (System.Windows.Media.Brush)FindResource(isError ? "StatusLiveBrush" : "TextSecondaryBrush");
        }

        private void LoadData()
        {
            try
            {
                if (Grid == null || TxtSummary == null) return;
                var list = AppSettings.Current.ScheduledReminders ?? new System.Collections.Generic.List<ScheduledReminder>();
                var now = DateTime.UtcNow;
                var selected = Grid.SelectedItem as ScheduledReminder;
                _items = new ObservableCollection<ScheduledReminder>(
                    ReminderListPolicy.FilterAndSort(list, CbOnlyFuture?.IsChecked == true, now));
                Grid.ItemsSource = _items;
                if (selected != null)
                {
                    var restored = _items.FirstOrDefault(x => x.Id == selected.Id);
                    if (restored != null) Grid.SelectedItem = restored;
                }

                TxtSummary.Text = string.Format(
                    Loc("ReminderList_SummaryFmt", "共 {0} 项 · {1} 项等待触发"),
                    _items.Count,
                    _items.Count(x => x.Enabled && !x.Completed && x.StartAtUtc >= now));
                EmptyState.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtEmpty.Text = Loc("ReminderList_EmptyTitle", "暂无预约");
                TxtEmptyHint.Text = Loc("ReminderList_EmptyHint", "调整筛选条件，或从节目单中创建新的预约。");
                UpdateActionState();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ReminderList] load failed: {ex.Message}");
                SetFeedback("ReminderList_ActionFailed", "操作未完成，请刷新后重试。", true);
            }
        }

        private void UpdateActionState()
        {
            try
            {
                if (Grid == null || BtnEdit == null || BtnDelete == null) return;
                var hasRowSelection = Grid.SelectedItem is ScheduledReminder;
                var hasChecked = _items.Any(x => x.Selected);
                var hasRows = Grid.SelectedItems != null && Grid.SelectedItems.Count > 0;
                BtnEdit.IsEnabled = hasRowSelection;
                BtnDelete.IsEnabled = hasChecked || hasRows;
                if (!hasRowSelection && !hasChecked && !hasRows)
                {
                    TxtFeedback.Text = Loc("ReminderList_SelectHint", "勾选或选择一项预约后可编辑、删除。");
                    TxtFeedback.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ReminderList] action state failed: {ex.Message}");
            }
        }

        private void FilterChanged(object sender, RoutedEventArgs e)
        {
            if (IsLoaded) LoadData();
        }

        private void Grid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
            => UpdateActionState();

        private void RowSelection_Click(object sender, RoutedEventArgs e)
            => UpdateActionState();

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadData();
            SetFeedback("ReminderList_Refreshed", "预约列表已刷新。");
        }

        private void BtnEdit_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is not ScheduledReminder r) return;
                var initialRecordMode = !string.IsNullOrWhiteSpace(r.RecordMode)
                    ? r.RecordMode
                    : r.Action == "record_back" ? "back" : "front";
                var dlg = new ReminderDialog(
                    r.ChannelName,
                    r.Note,
                    r.StartAtUtc.ToLocalTime(),
                    r.EndTimeUtc.ToLocalTime(),
                    r.PreAlertSeconds,
                    r.Action,
                    r.PlayMode ?? "default",
                    initialRecordMode,
                    r.RecordDurationMin)
                {
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Topmost = Topmost
                };
                if (dlg.ShowDialog() == true)
                {
                    r.PreAlertSeconds = dlg.PreAlertSeconds;
                    r.Action = dlg.Action;
                    r.PlayMode = dlg.PlayMode;
                    r.RecordMode = dlg.RecordMode;
                    r.RecordDurationMin = dlg.RecordDurationMin;
                    AppSettings.Current.Save();
                    ReminderService.Instance.Start();
                    LoadData();
                    NotifyRemindersChanged();
                    SetFeedback("ReminderList_Updated", "预约已更新。");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ReminderList] edit failed: {ex.Message}");
                SetFeedback("ReminderList_ActionFailed", "操作未完成，请刷新后重试。", true);
            }
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var selectedRows = Grid.SelectedItems?.Cast<ScheduledReminder>();
                var targets = ReminderListPolicy.ResolveDeletionTargets(_items, selectedRows);
                if (targets.Count == 0) return;
                var ids = targets.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var r in targets) _items.Remove(r);
                AppSettings.Current.ScheduledReminders.RemoveAll(x => ids.Contains(x.Id));
                AppSettings.Current.Save();
                ReminderService.Instance.Start();
                LoadData();
                NotifyRemindersChanged();
                SetFeedback("ReminderList_DeletedFmt", "已删除 {0} 项预约。", false, targets.Count);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ReminderList] delete failed: {ex.Message}");
                SetFeedback("ReminderList_ActionFailed", "操作未完成，请刷新后重试。", true);
            }
        }

        private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                foreach (var item in _items) item.Selected = true;
                Grid.Items.Refresh();
                UpdateActionState();
            }
            catch (Exception ex) { Debug.WriteLine($"[ReminderList] select all failed: {ex.Message}"); }
        }

        private void BtnInvert_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                foreach (var item in _items) item.Selected = !item.Selected;
                Grid.Items.Refresh();
                UpdateActionState();
            }
            catch (Exception ex) { Debug.WriteLine($"[ReminderList] invert failed: {ex.Message}"); }
        }
    }
}
