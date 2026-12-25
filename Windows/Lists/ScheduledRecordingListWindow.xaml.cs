using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient
{
    public partial class ScheduledRecordingListWindow : Window
    {
        private string _currentStatusFilter = "";
        private bool _isClosed;
        private bool _uiInitialized;

        public ScheduledRecordingListWindow()
        {
            InitializeComponent();
            _uiInitialized = true;
            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            try { Helpers.ThemeHelper.ApplyTitleBarByTheme(this); } catch { }
            try { ScheduledRecordingManager.Instance.RecordingUpdated += OnRecordingUpdated; } catch { }
            try { ScheduledRecordingManager.Instance.RecordingStarted += OnRecordingStarted; } catch { }
            LoadData();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            try { ScheduledRecordingManager.Instance.RecordingUpdated -= OnRecordingUpdated; } catch { }
            try { ScheduledRecordingManager.Instance.RecordingStarted -= OnRecordingStarted; } catch { }
        }

        private void OnRecordingUpdated(object? sender, ScheduledRecordingInfo e)
        {
            try
            {
                if (!_isClosed) Dispatcher.Invoke(LoadData);
            }
            catch { }
        }

        private void OnRecordingStarted(object? sender, ScheduledRecordingInfo e)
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

        private void LoadData()
        {
            try
            {
                var manager = ScheduledRecordingManager.Instance;
                var allRecordings = manager.GetAll();
                var recordings = allRecordings
                    .Where(r => RecordingListPolicy.MatchesStatusFilter(r, _currentStatusFilter))
                    .ToList();
                var selectedItem = Grid.SelectedItem as ScheduledRecordingInfo;

                Grid.ItemsSource = recordings;
                if (selectedItem != null)
                {
                    var restoredItem = recordings.FirstOrDefault(r => r.Id == selectedItem.Id);
                    if (restoredItem != null) Grid.SelectedItem = restoredItem;
                }

                var frontCount = manager.ActiveFrontRecordingCount;
                var backCount = manager.ActiveBackRecordingCount;
                var maxBack = manager.MaxBackgroundRecordings;
                TxtFrontCount.Text = string.Format(Loc("ScheduledRecordingList_FrontCount", "前台: {0}/1"), frontCount);
                TxtBackCount.Text = string.Format(Loc("ScheduledRecordingList_BackCount", "后台: {0}/{1}"), backCount, maxBack);
                TxtListSummary.Text = string.Format(Loc("RecordingList_SummaryFmt", "显示 {0} / {1} 项"), recordings.Count, allRecordings.Count);

                EmptyState.Visibility = recordings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtEmpty.Text = Loc("RecordingList_EmptyTitle", "暂无录制任务");
                TxtEmptyHint.Text = allRecordings.Count == 0
                    ? Loc("RecordingList_EmptyHint", "发起实时录制或预约录制后，任务会显示在这里。")
                    : Loc("RecordingList_EmptyFilterHint", "当前状态下没有任务，试试其他筛选条件。");
                UpdateActionState();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RecordingList] load failed: {ex.Message}");
                SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true);
            }
        }

        private void UpdateActionState()
        {
            try
            {
                var manager = ScheduledRecordingManager.Instance;
                var info = Grid.SelectedItem as ScheduledRecordingInfo;
                BtnStop.IsEnabled = info != null && RecordingListPolicy.CanStop(info);
                BtnCancel.IsEnabled = info != null && RecordingListPolicy.CanCancel(info);
                BtnDelete.IsEnabled = info != null && RecordingListPolicy.CanDelete(info) && manager.CanRemove(info.Id);
                BtnOpenFile.IsEnabled = info != null && RecordingListPolicy.CanOpenFile(info);
                BtnOpenFolder.IsEnabled = info != null;
                if (info == null)
                {
                    TxtFeedback.Text = Loc("RecordingList_SelectHint", "选择一项任务后可执行对应操作。");
                    TxtFeedback.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RecordingList] action state failed: {ex.Message}");
            }
        }

        private void SetFeedback(string key, string fallback, bool isError = false)
        {
            TxtFeedback.Text = Loc(key, fallback);
            TxtFeedback.Foreground = (System.Windows.Media.Brush)FindResource(isError ? "StatusLiveBrush" : "TextSecondaryBrush");
        }

        private void Grid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
            => UpdateActionState();

        private void CmbStatusFilter_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            // The initial selection is raised while InitializeComponent is still creating sibling controls.
            if (!_uiInitialized) return;
            if (CmbStatusFilter.SelectedItem is System.Windows.Controls.ComboBoxItem item)
            {
                _currentStatusFilter = item.Tag?.ToString() ?? "";
                LoadData();
            }
        }

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadData();
            SetFeedback("RecordingList_Refreshed", "列表已刷新。");
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is ScheduledRecordingInfo info && RecordingListPolicy.CanStop(info))
                {
                    ScheduledRecordingManager.Instance.StopRecording(info.Id);
                    LoadData();
                    SetFeedback("RecordingList_Stopped", "已请求停止录制。");
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] stop failed: {ex.Message}"); SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is ScheduledRecordingInfo info && RecordingListPolicy.CanCancel(info))
                {
                    ScheduledRecordingManager.Instance.CancelScheduled(info.Id);
                    LoadData();
                    SetFeedback("RecordingList_Cancelled", "已取消预约录制。");
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] cancel failed: {ex.Message}"); SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is ScheduledRecordingInfo info
                    && RecordingListPolicy.CanDelete(info)
                    && ScheduledRecordingManager.Instance.CanRemove(info.Id))
                {
                    ScheduledRecordingManager.Instance.RemoveCompleted(info.Id);
                    LoadData();
                    SetFeedback("RecordingList_Deleted", "已从列表中删除该录制任务。");
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] delete failed: {ex.Message}"); SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }

        private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is ScheduledRecordingInfo info && RecordingListPolicy.CanOpenFile(info))
                {
                    if (!string.IsNullOrWhiteSpace(info.FilePath) && File.Exists(info.FilePath))
                    {
                        Process.Start(new ProcessStartInfo(info.FilePath) { UseShellExecute = true });
                    }
                    else
                    {
                        SetFeedback("RecordingList_FileMissing", "录制文件不存在或尚未写入完成。", true);
                    }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] open file failed: {ex.Message}"); SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is not ScheduledRecordingInfo info) return;
                string? folder = null;
                if (!string.IsNullOrWhiteSpace(info.FilePath) && File.Exists(info.FilePath))
                {
                    folder = Path.GetDirectoryName(info.FilePath);
                }

                if (string.IsNullOrEmpty(folder) && !string.IsNullOrWhiteSpace(info.ChannelName))
                {
                    var config = AppSettings.Current.Recording;
                    var template = config?.DirTemplate ?? "recordings/{channel}";
                    folder = template.Replace("{channel}", info.ChannelName);
                    folder = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, folder));
                }

                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
                }
                else
                {
                    SetFeedback("RecordingList_FolderMissing", "未找到录制文件夹。", true);
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] open folder failed: {ex.Message}"); SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }
    }
}
