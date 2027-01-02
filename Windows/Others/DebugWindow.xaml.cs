using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using LibmpvIptvClient.Diagnostics;
using WinDialog = System.Windows.MessageBox;

namespace LibmpvIptvClient
{
    /// <summary>Row shown in the debug log list; a presentation-only projection of a Logger entry.</summary>
    public sealed class DebugLogRow
    {
        public DebugLogRow(LogEntry entry)
        {
            Timestamp = entry.Timestamp;
            TimeText = entry.TimeText;
            Level = entry.Level;
            LevelText = entry.LevelText;
            Category = entry.Category;
            Caller = entry.Caller;
            Message = entry.Message;
            CopyText = $"[{entry.TimeText}][{entry.LevelText}][{entry.Category}][{entry.Caller}] {entry.Message}";
        }

        public DateTime Timestamp { get; }
        public string TimeText { get; }
        public LogLevel Level { get; }
        public string LevelText { get; }
        public string Category { get; }
        public string Caller { get; }
        public string Message { get; }
        public string CopyText { get; }
    }

    public partial class DebugWindow : Window
    {
        /// <summary>The window loads at most the newest 500 matching entries by default to keep it light.</summary>
        internal const int MaxVisibleEntries = 500;

        private readonly ObservableCollection<DebugLogRow> _rows = new ObservableCollection<DebugLogRow>();
        private readonly ConcurrentQueue<LogEntry> _pending = new ConcurrentQueue<LogEntry>();
        private readonly HashSet<string> _knownCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _flushTimer;
        private readonly DispatcherTimer _searchTimer;

        private Window? _hookedOwner;
        private DependencyPropertyDescriptor? _ownerTopmostDescriptor;

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private bool _syncing;
        private bool _followTail = true;
        private LogLevel? _levelFilter;
        private string _categoryFilter = "";
        private string _searchText = "";

        public DebugWindow()
        {
            _syncing = true;
            InitializeComponent();
            LstLog.ItemsSource = _rows;

            var saved = LogLevelSelection.Normalize(AppSettings.Current?.LogLevelFilter);
            _levelFilter = LogLevelSelection.ToViewLevel(saved);
            SelectLevelItem(saved);
            RefreshCategoryItems();
            _syncing = false;

            Logger.OnEntry += OnEntry;
            Loaded += OnDebugWindowLoaded;
            Closed += OnClosed;
            PreviewKeyDown += OnPreviewKeyDown;

            // Batch UI updates instead of touching the list on every log call: the logger can fire from
            // any thread and high-frequency debug capture would otherwise flood the dispatcher.
            _flushTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
            _flushTimer.Tick += (_, _) => DrainPending();
            _flushTimer.Start();

            _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _searchTimer.Tick += (_, _) =>
            {
                _searchTimer.Stop();
                RebuildView();
            };

            UpdateLevelHint();
            RebuildView();
        }

        // ---- Owner z-order -----------------------------------------------------------------
        // The player's video surface is a WinForms child HWND inside the main window. The debug window
        // stays in the top-most band for its whole lifetime so neither the built-in player (fullscreen /
        // pinned) nor an external browser player can cover it; when the owner is activated, re-insert the
        // log at the top of that band without stealing focus from the player.

        void OnDebugWindowLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnDebugWindowLoaded;
            AttachOwnerHooks();
            SyncWithOwner();
        }

        void AttachOwnerHooks()
        {
            if (_hookedOwner != null || Owner == null) return;
            _hookedOwner = Owner;
            _hookedOwner.Activated += Owner_Activated;
            _ownerTopmostDescriptor = DependencyPropertyDescriptor.FromProperty(Window.TopmostProperty, typeof(Window));
            _ownerTopmostDescriptor?.AddValueChanged(_hookedOwner, Owner_TopmostChanged);
        }

        void DetachOwnerHooks()
        {
            var owner = _hookedOwner;
            _hookedOwner = null;
            if (owner != null)
            {
                try { owner.Activated -= Owner_Activated; } catch { }
                try { _ownerTopmostDescriptor?.RemoveValueChanged(owner, Owner_TopmostChanged); } catch { }
            }
            _ownerTopmostDescriptor = null;
        }

        void Owner_Activated(object? sender, EventArgs e) => SyncWithOwner();

        void Owner_TopmostChanged(object? sender, EventArgs e) => SyncWithOwner();

        void SyncWithOwner()
        {
            var owner = _hookedOwner ?? Owner;
            // The debug log must stay visible while the player runs: in VOD it can be either the
            // built-in video surface (top-most in fullscreen/pinned mode) or an external browser
            // player. Keep the log window in the top-most band for its whole lifetime, and when the
            // owner is top-most as well, re-insert the log directly above it.
            try
            {
                if (!Topmost) Topmost = true;
            }
            catch { }
            EnsureAboveOwner(owner);
        }

        void EnsureAboveOwner(Window? owner)
        {
            try
            {
                if (owner == null || !IsLoaded) return;
                var ownerHandle = new WindowInteropHelper(owner).Handle;
                var myHandle = new WindowInteropHelper(this).Handle;
                if (ownerHandle == IntPtr.Zero || myHandle == IntPtr.Zero) return;
                // Keep the log in the top-most band without stealing focus from the player.
                SetWindowPos(myHandle, new IntPtr(-1), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch { }
        }

        private static string L(string key, string fallback)
            => Helpers.ResxLocalizer.Get(key, fallback);

        // ---- Logger events / list maintenance ------------------------------------------------

        void OnEntry(LogEntry entry)
        {
            if (entry == null) return;
            _pending.Enqueue(entry);
        }

        void DrainPending()
        {
            if (_pending.IsEmpty) return;

            var hasNewCategory = false;
            while (_pending.TryDequeue(out var entry))
            {
                if (!_knownCategories.Contains(entry.Category)) hasNewCategory = true;
                if (!LogViewFilter.Matches(entry, _levelFilter, _categoryFilter, _searchText)) continue;

                _rows.Add(new DebugLogRow(entry));
                while (_rows.Count > MaxVisibleEntries) _rows.RemoveAt(0);
            }

            if (hasNewCategory) RefreshCategoryItems();
            if (_followTail) ScrollToLatest();
            UpdateEmptyState();
            UpdateStatus();
        }

        void RebuildView()
        {
            IEnumerable<LogEntry> source = Logger.GetRecentEntries();
            var matched = source
                .Where(e => LogViewFilter.Matches(e, _levelFilter, _categoryFilter, _searchText))
                .ToList();
            if (matched.Count > MaxVisibleEntries)
                matched = matched.GetRange(matched.Count - MaxVisibleEntries, MaxVisibleEntries);

            _rows.Clear();
            foreach (var entry in matched) _rows.Add(new DebugLogRow(entry));

            if (_followTail) ScrollToLatest();
            UpdateEmptyState();
            UpdateStatus();
        }

        void ScrollToLatest()
        {
            if (_rows.Count == 0) return;
            try { LstLog.ScrollIntoView(_rows[_rows.Count - 1]); } catch { }
        }

        void UpdateEmptyState()
        {
            TxtEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void UpdateStatus()
        {
            TxtStatus.Text = string.Format(
                L("UI_LogStatus", "显示 {0} 条（最近 {1} 条）· 缓冲 {2} 条"),
                _rows.Count, MaxVisibleEntries, Logger.BufferedCount);

            var capture = string.Format(L("UI_LogCapture", "采集下限：{0}"), Logger.LevelToText(Logger.MinimumLevel));
            var file = Logger.GetLatestLogFile();
            var fileName = string.IsNullOrEmpty(file) ? "" : Path.GetFileName(file);
            TxtCapture.Text = string.IsNullOrEmpty(fileName) ? capture : $"{capture}  ·  {fileName}";
            TxtCapture.ToolTip = file;
        }

        void RefreshCategoryItems()
        {
            var categories = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in Logger.GetRecentEntries()) categories.Add(e.Category);
            _knownCategories.Clear();
            foreach (var c in categories) _knownCategories.Add(c);

            var existing = CmbModule.Items.OfType<ComboBoxItem>().Skip(1).Select(i => i.Tag as string ?? "").ToList();
            if (CmbModule.Items.Count > 0 && existing.Count == categories.Count
                && existing.SequenceEqual(categories, StringComparer.OrdinalIgnoreCase))
                return;

            var previous = _syncing;
            _syncing = true;
            try
            {
                CmbModule.Items.Clear();
                CmbModule.Items.Add(new ComboBoxItem { Content = L("UI_LogModuleAll", "全部模块"), Tag = "" });
                foreach (var c in categories) CmbModule.Items.Add(new ComboBoxItem { Content = c, Tag = c });
                var target = _categoryFilter;
                var select = CmbModule.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => string.Equals(i.Tag as string, target, StringComparison.OrdinalIgnoreCase))
                    ?? CmbModule.Items[0];
                CmbModule.SelectedItem = select;
            }
            finally { _syncing = previous; }
        }

        // ---- Level selection (the single capture switch) ------------------------------------

        void SelectLevelItem(string token)
        {
            var normalized = LogLevelSelection.Normalize(token);
            foreach (var item in CmbLogLevel.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Tag as string, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    CmbLogLevel.SelectedItem = item;
                    return;
                }
            }
            CmbLogLevel.SelectedIndex = 0;
        }

        void CmbLogLevel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing) return;
            if (CmbLogLevel.SelectedItem is not ComboBoxItem item || item.Tag is not string rawToken) return;

            var normalized = LogLevelSelection.Normalize(rawToken);
            _levelFilter = LogLevelSelection.ToViewLevel(normalized);
            // Picking DEBUG/TRACE starts detailed collection; selecting another level stops it but keeps
            // the normal Info-and-above minimum so warnings and errors are never lost from the files.
            Logger.MinimumLevel = LogLevelSelection.ToCaptureMinimum(normalized);

            try
            {
                AppSettings.Current.LogLevelFilter = normalized;
                AppSettings.Current.Save();
            }
            catch { }

            UpdateLevelHint();
            RebuildView();
        }

        void UpdateLevelHint()
        {
            var (key, fallback) = _levelFilter switch
            {
                LogLevel.Trace => ("UI_LogLevelHintTrace", "跟踪：最详细的执行步骤；选择后开始采集调试日志，仅显示 TRACE"),
                LogLevel.Debug => ("UI_LogLevelHintDebug", "调试：详细调试信息；选择后开始采集调试日志，仅显示 DEBUG"),
                LogLevel.Info => ("UI_LogLevelHintInfo", "信息：常规运行里程碑（起播、频道与节目单加载等），仅显示 INFO"),
                LogLevel.Warning => ("UI_LogLevelHintWarn", "警告：降级、回退、重试与拦截，仅显示 WARN"),
                LogLevel.Error => ("UI_LogLevelHintError", "错误：操作失败，仅显示 ERROR"),
                LogLevel.Fatal => ("UI_LogLevelHintFatal", "致命：未处理异常或崩溃，仅显示 FATAL"),
                _ => ("UI_LogLevelHintAll", "全部：显示所有级别（默认加载最近 500 条）")
            };
            TxtLevelHint.Text = L(key, fallback);
        }

        void CmbModule_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing) return;
            _categoryFilter = (CmbModule.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            RebuildView();
        }

        // ---- Search ------------------------------------------------------------------------

        void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (TxtSearchHint != null)
                TxtSearchHint.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (_syncing) return;
            _searchText = TxtSearch.Text ?? "";
            _searchTimer.Stop();
            _searchTimer.Start();
        }

        // ---- Follow latest / pause ----------------------------------------------------------

        void SetFollow(bool follow)
        {
            _followTail = follow;
            if (BtnFollow.IsChecked != follow) BtnFollow.IsChecked = follow;
            BtnBackToLatest.Visibility = follow ? Visibility.Collapsed : Visibility.Visible;
            if (follow) ScrollToLatest();
        }

        void BtnFollow_Click(object sender, RoutedEventArgs e) => SetFollow(BtnFollow.IsChecked == true);

        void BtnBackToLatest_Click(object sender, RoutedEventArgs e) => SetFollow(true);

        void LstLog_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // Scrolling up means the user is reading history: pause the auto-follow instead of fighting them.
            if (e.Delta > 0 && _followTail) SetFollow(false);
        }

        // ---- Actions -----------------------------------------------------------------------

        void CopyVisible()
        {
            var selected = LstLog.SelectedItems.OfType<DebugLogRow>().ToList();
            var rows = selected.Count > 0 ? selected : _rows.ToList();
            if (rows.Count == 0) return;

            var sb = new StringBuilder();
            foreach (var row in rows) sb.AppendLine(row.CopyText);
            try { System.Windows.Clipboard.SetText(sb.ToString()); } catch { }
        }

        void BtnCopy_Click(object sender, RoutedEventArgs e) => CopyVisible();

        void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            // View-only clear: the log files and the in-memory buffer stay intact.
            _rows.Clear();
            UpdateEmptyState();
            UpdateStatus();
        }

        void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dir = Logger.GetLogDirectory();
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                {
                    WinDialog.Show("日志目录不存在", "打开失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                WinDialog.Show($"打开日志目录失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var logDir = Logger.GetLogDirectory();
                if (string.IsNullOrEmpty(logDir) || !Directory.Exists(logDir))
                {
                    WinDialog.Show("日志目录不存在", "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (Directory.GetFiles(logDir, "SrcBox-*.log").Length == 0)
                {
                    WinDialog.Show("没有找到日志文件", "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    // One zip instead of one file: a playback report needs the player log *and* the newest mpv
                    // logs (mpv-*-main-*.log names the RTSP session that stayed silent), and users kept sending
                    // only the first one.
                    Filter = "日志压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
                    FileName = $"SrcBox-logs-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                    Title = "导出日志"
                };

                if (saveDialog.ShowDialog() == true)
                {
                    var count = Diagnostics.LogBundleExporter.Build(
                        saveDialog.FileName,
                        logDir,
                        Logger.GetLatestLogFile(),
                        Logger.GetLatestDebugLogFile());

                    if (count == 0)
                    {
                        WinDialog.Show("没有找到日志文件", "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    WinDialog.Show($"已打包 {count} 个日志文件到:\n{saveDialog.FileName}\n\n反馈播放问题时把整个 zip 发到 issue 即可。",
                        "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                WinDialog.Show($"导出失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ---- Window chrome -----------------------------------------------------------------

        void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (e.ClickCount == 2)
                {
                    WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                    return;
                }
                if (e.ButtonState == MouseButtonState.Pressed) DragMove();
            }
            catch { }
        }

        void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        void BtnMaximize_Click(object sender, RoutedEventArgs e)
            => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            try
            {
                if (e.Key == Key.F1)
                {
                    Close();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    TxtSearch.Focus();
                    TxtSearch.SelectAll();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Escape && TxtSearch.IsKeyboardFocusWithin)
                {
                    TxtSearch.Clear();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
                    && !TxtSearch.IsKeyboardFocusWithin)
                {
                    CopyVisible();
                    e.Handled = true;
                }
            }
            catch { }
        }

        void OnClosed(object? sender, EventArgs e)
        {
            DetachOwnerHooks();
            Logger.OnEntry -= OnEntry;
            _flushTimer.Stop();
            _searchTimer.Stop();
        }
    }
}
