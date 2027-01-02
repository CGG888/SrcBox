using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LibmpvIptvClient.Diagnostics;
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
            try { Logger.Debug("[Recording] 录制任务列表窗口已打开"); } catch { }
            LoadData();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            try { ScheduledRecordingManager.Instance.RecordingUpdated -= OnRecordingUpdated; } catch { }
            try { ScheduledRecordingManager.Instance.RecordingStarted -= OnRecordingStarted; } catch { }
            try { Logger.Debug("[Recording] 录制任务列表窗口已关闭"); } catch { }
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
                try { Logger.Debug($"[Recording] 录制任务列表已刷新 total={allRecordings.Count} shown={recordings.Count} filter='{_currentStatusFilter}' front={frontCount}/1 back={backCount}/{maxBack}"); } catch { }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RecordingList] load failed: {ex.Message}");
                try { Logger.Warn($"[Recording] 刷新录制任务列表失败 filter='{_currentStatusFilter}' error={ex.GetType().Name} message={ex.Message}"); } catch { }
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
                try { Logger.Debug($"[Recording] 更新录制任务操作状态失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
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
                try { Logger.Debug($"[Recording] 录制任务筛选变更 filter='{_currentStatusFilter}'"); } catch { }
                LoadData();
            }
        }

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            try { Logger.Debug("[Recording] 用户点击刷新录制任务列表"); } catch { }
            LoadData();
            SetFeedback("RecordingList_Refreshed", "列表已刷新。");
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is ScheduledRecordingInfo info && RecordingListPolicy.CanStop(info))
                {
                    try { Logger.Info($"[Recording] 用户从任务列表停止录制 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} type={info.Type}"); } catch { }
                    ScheduledRecordingManager.Instance.StopRecording(info.Id);
                    LoadData();
                    SetFeedback("RecordingList_Stopped", "已请求停止录制。");
                }
                else
                {
                    try { Logger.Debug("[Recording] 停止录制被忽略：未选择可停止的任务"); } catch { }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] stop failed: {ex.Message}"); try { Logger.Error($"[Recording] 从任务列表停止录制异常 error={ex.GetType().Name} message={ex.Message}"); } catch { } SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is ScheduledRecordingInfo info && RecordingListPolicy.CanCancel(info))
                {
                    try { Logger.Info($"[Recording] 用户从任务列表取消预约 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} start={info.ScheduledStart:yyyy-MM-dd HH:mm:ss}"); } catch { }
                    ScheduledRecordingManager.Instance.CancelScheduled(info.Id);
                    LoadData();
                    SetFeedback("RecordingList_Cancelled", "已取消预约录制。");
                }
                else
                {
                    try { Logger.Debug("[Recording] 取消预约被忽略：未选择可取消的任务"); } catch { }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] cancel failed: {ex.Message}"); try { Logger.Error($"[Recording] 从任务列表取消预约异常 error={ex.GetType().Name} message={ex.Message}"); } catch { } SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is ScheduledRecordingInfo info
                    && RecordingListPolicy.CanDelete(info)
                    && ScheduledRecordingManager.Instance.CanRemove(info.Id))
                {
                    try { Logger.Info($"[Recording] 用户从任务列表删除录制任务 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} status={info.Status} file={info.FilePath}"); } catch { }
                    ScheduledRecordingManager.Instance.RemoveCompleted(info.Id);
                    LoadData();
                    SetFeedback("RecordingList_Deleted", "已从列表中删除该录制任务。");
                }
                else
                {
                    try { Logger.Debug("[Recording] 删除录制任务被忽略：未选择可删除的任务"); } catch { }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] delete failed: {ex.Message}"); try { Logger.Error($"[Recording] 从任务列表删除录制任务异常 error={ex.GetType().Name} message={ex.Message}"); } catch { } SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }

        private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is ScheduledRecordingInfo info && RecordingListPolicy.CanOpenFile(info))
                {
                    if (!string.IsNullOrWhiteSpace(info.FilePath) && File.Exists(info.FilePath))
                    {
                        try { Logger.Info($"[Recording] 用户打开录制文件 id={info.Id} file={info.FilePath}"); } catch { }
                        Process.Start(new ProcessStartInfo(info.FilePath) { UseShellExecute = true });
                    }
                    else
                    {
                        try { Logger.Warn($"[Recording] 打开录制文件失败：文件不存在或尚未写入完成 id={info.Id} file={info.FilePath ?? ""}"); } catch { }
                        SetFeedback("RecordingList_FileMissing", "录制文件不存在或尚未写入完成。", true);
                    }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] open file failed: {ex.Message}"); try { Logger.Error($"[Recording] 打开录制文件异常 error={ex.GetType().Name} message={ex.Message}"); } catch { } SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is not ScheduledRecordingInfo info) return;
                var scanRoot = RecordingIndexService.ResolveLocalScanRoot();
                if (!RecordingFileOperations.OpenContainingFolder(
                        info.FilePath, scanRoot, out _, out var openError))
                {
                    Debug.WriteLine($"[RecordingList] open folder failed: {openError}");
                    try { Logger.Warn($"[Recording] 打开录制文件夹失败 id={info.Id} file={info.FilePath ?? ""} scanRoot={scanRoot} error={openError ?? ""}"); } catch { }
                    SetFeedback("RecordingList_FolderMissing", "未找到录制文件夹。", true);
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[RecordingList] open folder failed: {ex.Message}"); try { Logger.Error($"[Recording] 打开录制文件夹异常 error={ex.GetType().Name} message={ex.Message}"); } catch { } SetFeedback("RecordingList_ActionFailed", "操作未完成，请刷新后重试。", true); }
        }
    }
}
