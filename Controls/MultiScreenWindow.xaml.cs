using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using WF = System.Windows.Forms;
using System.Runtime.InteropServices;

namespace LibmpvIptvClient.Controls
{
    public partial class MultiScreenWindow : Window
    {
        private int _screenCount;
        private int _cols;
        private int _rows;
        private int _focusedIndex = -1;
        private MpvInterop[] _players;
        private Border[] _borders;
        private Channel[] _channels;
        private WF.Panel[] _panels;
        private System.Windows.Controls.TextBlock[] _screenNumbers;
        private WF.Label[] _numberLabels;
        private Func<IReadOnlyList<Channel>>? _getChannelsCallback;
        private List<ChannelGroupData> _channelGroups = new();
        private double _volume = 100;
        private string _multiScreenDecodeMode = MultiScreenDecodeOptions.Auto;
        private bool _isFullscreen = false;
        private System.Windows.Threading.DispatcherTimer? _topBarTimer;
        private System.Windows.Threading.DispatcherTimer? _mousePollTimer;
        private int[] _sourceIndexes;
        // Reconnection support
        private System.Windows.Threading.DispatcherTimer? _reconnectTimer;
        private System.Windows.Threading.DispatcherTimer?[] _reconnectTimers;
        private int[] _reconnectAttempts;
        private bool[] _reconnecting;
        private bool[] _playRequested;
        private MultiScreenPlaybackMonitor[] _healthMonitors;
        private MultiScreenDecodeGuard[] _decodeGuards;
        private bool[] _hardwareRequested;
        private bool[] _decodeFallback;
        private int _decodeFallbackCount;
        private bool _sessionSoftwareFallback;

        public MultiScreenWindow(int screenCount, Func<IReadOnlyList<Channel>>? getChannelsCallback, List<ChannelGroupData>? channelGroups = null)
        {
            InitializeComponent();
            _screenCount = screenCount;
            _getChannelsCallback = getChannelsCallback;
            _channelGroups = channelGroups ?? new();
            _players = new MpvInterop[screenCount];
            _borders = new Border[screenCount];
            _channels = new Channel[screenCount];
            _panels = new WF.Panel[screenCount];
            _screenNumbers = new System.Windows.Controls.TextBlock[screenCount];
            _numberLabels = new WF.Label[screenCount];
            _sourceIndexes = new int[screenCount];
            _reconnectTimers = new System.Windows.Threading.DispatcherTimer?[screenCount];
            _reconnectAttempts = new int[screenCount];
            _reconnecting = new bool[screenCount];
            _playRequested = new bool[screenCount];
            _healthMonitors = new MultiScreenPlaybackMonitor[screenCount];
            _decodeGuards = new MultiScreenDecodeGuard[screenCount];
            _hardwareRequested = new bool[screenCount];
            _decodeFallback = new bool[screenCount];
            _multiScreenDecodeMode = MultiScreenDecodeOptions.Normalize(AppSettings.Current.MultiScreenDecoder);
            _volume = Math.Clamp(AppSettings.Current.Volume, 0, 100);
            for (int i = 0; i < screenCount; i++)
            {
                _healthMonitors[i] = new MultiScreenPlaybackMonitor();
                _decodeGuards[i] = new MultiScreenDecodeGuard();
            }

            // Set dynamic title based on screen count using localized format string
            var titleFormat = System.Windows.Application.Current.FindResource("MultiScreen_TitleFormat")?.ToString() ?? "多屏播放-{0}屏";
            var dynamicTitle = string.Format(titleFormat, screenCount);
            Title = dynamicTitle;
            TitleTextBlock.Text = dynamicTitle;

            SetupGrid();
            Loaded += OnLoaded;
            MouseMove += OnMouseMove;
            Logger.Debug($"[MultiScreen] 初始化多屏窗口 screens={screenCount} groups={_channelGroups.Count} decodeMode={_multiScreenDecodeMode} volume={_volume:0}");
        }

        private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            CheckShowTopBar();
        }

        private void Overlay_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_isFullscreen) return;

            var mousePos = WF.Control.MousePosition;
            var topBarRect = new System.Drawing.Rectangle(
                (int)Left, (int)Top, (int)Width, 28);

            if (topBarRect.Contains(mousePos))
            {
                TopBarBorder.Visibility = Visibility.Visible;
                _topBarTimer?.Stop();
            }
        }

        private void Overlay_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_isFullscreen) return;

            var mousePos = WF.Control.MousePosition;
            var topBarRect = new System.Drawing.Rectangle(
                (int)Left, (int)Top, (int)Width, 28);

            if (topBarRect.Contains(mousePos))
            {
                TopBarBorder.Visibility = Visibility.Visible;
                _topBarTimer?.Stop();
            }
            else if (TopBarBorder.Visibility == Visibility.Visible)
            {
                TopBarBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void CheckShowTopBar()
        {
            if (!_isFullscreen) return;

            var mousePos = WF.Control.MousePosition;
            var topBarRect = new System.Drawing.Rectangle(
                (int)Left, (int)Top, (int)Width, 28);

            if (topBarRect.Contains(mousePos))
            {
                TopBarBorder.Visibility = Visibility.Visible;
                _topBarTimer?.Stop();
            }
            else if (TopBarBorder.Visibility == Visibility.Visible)
            {
                TopBarBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void OnLoaded(object? sender, RoutedEventArgs e)
        {
            CreatePlayers();
            SetFocus(0);  // Auto-select first screen so keyboard shortcuts work immediately
            // Do not re-issue Focus() from Activated: a re-entrant focus change during activation
            // made WPF's text-services bridge throw InvalidCastException on some systems. The window
            // still receives KeyDown at window level; the guarded call here only primes initial focus.
            try { Focus(); } catch { }
            StartReconnectTimer();
        }
        private void StartReconnectTimer()
        {
            _reconnectTimer?.Stop();
            _reconnectTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _reconnectTimer.Tick += (s, e) => CheckPlayerHealth();
            _reconnectTimer.Start();
        }

        private void CheckPlayerHealth()
        {
            var now = DateTime.UtcNow;
            for (int i = 0; i < _screenCount; i++)
            {
                var player = _players[i];
                if (_reconnecting[i] || player == null || _channels[i] == null || !_playRequested[i]) continue;

                var snapshot = player.GetMultiScreenPlaybackSnapshot();
                var fallbackReason = _decodeGuards[i].Observe(now, _hardwareRequested[i], snapshot);
                if (fallbackReason != MultiScreenDecodeFallbackReason.None && !_decodeFallback[i])
                {
                    HandleDecodeFallback(i, fallbackReason);
                    continue;
                }

                var monitor = _healthMonitors[i];
                var condition = monitor.Observe(now, snapshot);
                if (condition == MultiScreenPlaybackCondition.Healthy)
                {
                    if (monitor.IsStable(now))
                    {
                        _reconnectAttempts[i] = 0;
                    }
                    continue;
                }

                var reason = condition == MultiScreenPlaybackCondition.Ended ? "stream ended" : "playback stalled";
                Logger.Warn($"[MultiScreen] 屏幕播放异常需重连 screen={i + 1} reason={reason} attempts={_reconnectAttempts[i]} channel={_channels[i]?.Name ?? ""}");
                ScheduleReconnect(i);
            }
        }

        /// <summary>
        /// Moves one tile from the hardware decode pipeline to the software pipeline after mpv
        /// reported no active hardware decoder or the tile kept falling behind the display rate.
        /// The reload re-creates the decoder with hwdec=no; two fallbacks in one session mark the
        /// machine as unable to sustain hardware decoding so later loads skip the hardware path.
        /// </summary>
        private void HandleDecodeFallback(int screenIndex, MultiScreenDecodeFallbackReason reason)
        {
            _decodeFallback[screenIndex] = true;
            _hardwareRequested[screenIndex] = false;
            _decodeFallbackCount++;
            if (_decodeFallbackCount >= 2) _sessionSoftwareFallback = true;

            Logger.Warn($"[MultiScreen] 屏幕硬件解码回退到软件 screen={screenIndex + 1} reason={reason} sessionFallbacks={_decodeFallbackCount} sessionSoftwareFallback={_sessionSoftwareFallback} channel={_channels[screenIndex]?.Name ?? ""}");
            try { _players[screenIndex]?.ApplyMultiScreenSoftwareDecode(); } catch { }

            if (_playRequested[screenIndex] && _channels[screenIndex] != null)
            {
                CancelPendingReconnect(screenIndex);
                ReconnectChannel(screenIndex, _channels[screenIndex], _sourceIndexes[screenIndex]);
            }
        }

        /// <summary>Applies the session software fallback before a tile starts a new load.</summary>
        private void EnsureDecodePolicyForLoad(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            if (!_decodeFallback[screenIndex] && !_sessionSoftwareFallback) return;

            _decodeFallback[screenIndex] = true;
            _hardwareRequested[screenIndex] = false;
            try { _players[screenIndex]?.ApplyMultiScreenSoftwareDecode(); } catch { }
        }

        private void ScheduleReconnect(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            if (_reconnecting[screenIndex]) return; // Already reconnecting
            if (!_playRequested[screenIndex] || _channels[screenIndex] == null) return;

            _reconnecting[screenIndex] = true;
            // Exponential back-off is capped, not abandoned: a live wall should keep recovering
            // after a longer upstream outage instead of giving up permanently after a few tries.
            var attempt = _reconnectAttempts[screenIndex];
            var delay = Math.Min(2000 * (1 << Math.Min(attempt, 5)), 60000); // 2s, 4s, 8s ... max 60s
            _reconnectAttempts[screenIndex] = Math.Min(attempt + 1, 30);

            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delay) };
            _reconnectTimers[screenIndex]?.Stop();
            _reconnectTimers[screenIndex] = timer;
            timer.Tick += (s, e) => {
                timer.Stop();
                if (_reconnectTimers[screenIndex] == timer) _reconnectTimers[screenIndex] = null;
                try
                {
                    if (_playRequested[screenIndex] && _channels[screenIndex] != null)
                    {
                        // Reconnect using the SAME source index that was selected before disconnect
                        var savedSourceIndex = _sourceIndexes[screenIndex];
                        ReconnectChannel(screenIndex, _channels[screenIndex], savedSourceIndex);
                    }
                }
                finally
                {
                    _reconnecting[screenIndex] = false;
                }
            };
            timer.Start();
            Logger.Debug($"[MultiScreen] 安排重连 screen={screenIndex + 1} delay={delay}ms attempt={_reconnectAttempts[screenIndex]} channel={_channels[screenIndex]?.Name ?? ""}");
        }

        private void CancelPendingReconnect(int screenIndex)
        {
            _reconnecting[screenIndex] = false;
            var timer = _reconnectTimers[screenIndex];
            _reconnectTimers[screenIndex] = null;
            try { timer?.Stop(); } catch { }
        }

        private void ReconnectChannel(int screenIndex, Channel channel, int sourceIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            if (sourceIndex < 0 || sourceIndex >= channel.Sources.Count) return;

            _channels[screenIndex] = channel;
            _sourceIndexes[screenIndex] = sourceIndex;
            var url = ResolveProtectedPlaybackUrl(channel, channel.Sources[sourceIndex].Url);
            if (url != null)
            {
                Logger.Info($"[MultiScreen] 屏幕重连播放 screen={screenIndex + 1} channel={channel.Name} source={sourceIndex + 1}/{channel.Sources.Count} url={url}");
                _playRequested[screenIndex] = true;
                EnsureDecodePolicyForLoad(screenIndex);
                var loadStartedUtc = DateTime.UtcNow;
                _healthMonitors[screenIndex].OnLoadStarted(loadStartedUtc);
                _decodeGuards[screenIndex].OnLoadStarted(loadStartedUtc);
                _players[screenIndex]?.LoadFile(url);
            }
            else
            {
                Logger.Warn($"[MultiScreen] 屏幕重连播放被拦截 reason=protected_gateway_credential screen={screenIndex + 1} channel={channel.Name} source={sourceIndex + 1}/{channel.Sources.Count} url={channel.Sources[sourceIndex].Url}");
            }

            if (_numberLabels[screenIndex] != null)
            {
                _numberLabels[screenIndex].Visible = false;
            }
        }

        /// <summary>Signs gateway URLs at the moment of each load, including every reconnect.</summary>
        private static string? ResolveProtectedPlaybackUrl(Channel channel, string? rawUrl)
        {
            var resolved = GatewayPlaybackPolicy.ResolveForChannel(channel, rawUrl);
            return resolved.IsBlocked || string.IsNullOrEmpty(resolved.Url) ? null : resolved.Url;
        }

        private void SetupGrid()
        {
            switch (_screenCount)
            {
                case 4: _cols = 2; _rows = 2; break;
                case 6: _cols = 3; _rows = 2; break;
                case 9: _cols = 3; _rows = 3; break;
                default: _cols = 2; _rows = 2; break;
            }

            for (int i = 0; i < _rows; i++)
            {
                MainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            }
            for (int j = 0; j < _cols; j++)
            {
                MainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            for (int i = 0; i < _screenCount; i++)
            {
                int row = i / _cols;
                int col = i % _cols;

                var panel = new WF.Panel 
                { 
                    BackColor = System.Drawing.Color.Black, 
                    Dock = WF.DockStyle.Fill 
                };
                panel.MouseDown += Panel_MouseDown;
                panel.MouseUp += Panel_MouseUp;
                panel.MouseMove += Panel_MouseMove;

                var screenNumberLabel = new WF.Label
                {
                    Text = (i + 1).ToString(),
                    ForeColor = System.Drawing.Color.FromArgb(180, 200, 200, 200),
                    Font = new System.Drawing.Font("Arial", 36, System.Drawing.FontStyle.Bold),
                    TextAlign = System.Drawing.ContentAlignment.MiddleCenter,
                    Dock = WF.DockStyle.None,
                    Size = new System.Drawing.Size(60, 60),
                    Location = new System.Drawing.Point(0, 0),
                    Tag = i,
                    BackColor = System.Drawing.Color.Transparent
                };
                screenNumberLabel.Paint += (s, e) =>
                {
                    if (s is WF.Label lbl && lbl.Tag is int idx)
                    {
                        if (_channels[idx] == null)
                        {
                            lbl.Visible = true;
                        }
                        else
                        {
                            lbl.Visible = false;
                        }
                    }
                };

                var border = new Border 
                { 
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(180, 255, 255, 255)),
                    Background = System.Windows.Media.Brushes.Black,
                    Tag = i
                };

                var host = new WindowsFormsHost { Child = panel };
                host.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                host.VerticalAlignment = System.Windows.VerticalAlignment.Stretch;

                var overlay = new Border 
                { 
                    Background = System.Windows.Media.Brushes.Transparent,
                    Tag = i,
                    IsHitTestVisible = true
                };
                overlay.MouseEnter += Overlay_MouseEnter;
                overlay.MouseMove += Overlay_MouseMove;

                var contentGrid = new System.Windows.Controls.Grid();
                contentGrid.Children.Add(host);
                contentGrid.Children.Add(overlay);
                border.Child = contentGrid;

                Grid.SetRow(border, row);
                Grid.SetColumn(border, col);
                MainGrid.Children.Add(border);

                _panels[i] = panel;
                _borders[i] = border;
                _screenNumbers[i] = new System.Windows.Controls.TextBlock { Tag = i };
                _numberLabels[i] = screenNumberLabel;
                panel.Controls.Add(screenNumberLabel);
            }
            Logger.Debug($"[MultiScreen] 多屏网格已构建 screens={_screenCount} cols={_cols} rows={_rows}");
        }

        private void Panel_MouseDown(object? sender, WF.MouseEventArgs e)
        {
            if (sender is WF.Panel panel)
            {
                int index = Array.IndexOf(_panels, panel);
                if (index >= 0)
                {
                    SetFocus(index);
                }
            }
        }

        private void Panel_MouseUp(object? sender, WF.MouseEventArgs e)
        {
            if (e.Button == WF.MouseButtons.Right)
            {
                if (sender is WF.Panel panel)
                {
                    int index = Array.IndexOf(_panels, panel);
                    if (index >= 0)
                    {
                        SetFocus(index);
                        ShowContextMenu(index, e.Location);
                    }
                }
            }
        }

        private void Panel_MouseMove(object? sender, WF.MouseEventArgs e)
        {
            if (!_isFullscreen) return;

            var mousePos = WF.Control.MousePosition;
            var topBarRect = new System.Drawing.Rectangle(
                (int)Left, (int)Top, (int)Width, 28);

            if (topBarRect.Contains(mousePos))
            {
                TopBarBorder.Visibility = Visibility.Visible;
                _topBarTimer?.Stop();
            }
            else if (TopBarBorder.Visibility == Visibility.Visible)
            {
                TopBarBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void TopBarBorder_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _topBarTimer?.Stop();
        }

        private void TopBarBorder_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_isFullscreen && TopBarBorder.Visibility == Visibility.Visible)
            {
                TopBarBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowContextMenu(int screenIndex, System.Drawing.Point position)
        {
            var menu = new ContextMenuStrip();

            var channelList = GetChannelList();
            Logger.Debug($"[MultiScreen] 打开屏幕右键菜单 screen={screenIndex + 1} channel={_channels[screenIndex]?.Name ?? ""} channels={channelList.Count} groups={_channelGroups.Count}");

            var playControl = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_PlayControl")?.ToString() ?? "播放控制");
            playControl.DropDownItems.Add(new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_PlayPause")?.ToString() ?? "播放/暂停", null, (s, e) => TogglePlayPause(screenIndex)));
            playControl.DropDownItems.Add(new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_Stop")?.ToString() ?? "停止", null, (s, e) => Stop(screenIndex)));
            playControl.DropDownItems.Add(new ToolStripSeparator());
            playControl.DropDownItems.Add(new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_Mute")?.ToString() ?? "静音", null, (s, e) => ToggleMute(screenIndex)));
            playControl.DropDownItems.Add(new ToolStripSeparator());
            playControl.DropDownItems.Add(new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_VolumeUp")?.ToString() ?? "音量 +", null, (s, e) => AdjustVolume(screenIndex, 10)));
            playControl.DropDownItems.Add(new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_VolumeDown")?.ToString() ?? "音量 -", null, (s, e) => AdjustVolume(screenIndex, -10)));
            playControl.DropDownItems.Add(new ToolStripMenuItem(string.Format(System.Windows.Application.Current.FindResource("MultiScreen_CurrentVolume")?.ToString() ?? "当前音量: {0}%", (int)_volume), null) { Enabled = false });
            playControl.DropDownItems.Add(new ToolStripSeparator());
            playControl.DropDownItems.Add(new ToolStripMenuItem(FormatDecodeStatus(screenIndex)) { Enabled = false });
            menu.Items.Add(playControl);

            var channelMenu = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_SwitchChannel")?.ToString() ?? "切换频道");
            if (_channelGroups.Count == 0)
            {
                foreach (var ch in channelList)
                {
                    var item = new ToolStripMenuItem(ch.Name, null, (s, e) => PlayChannel(screenIndex, ch));
                    if (_channels[screenIndex]?.Name == ch.Name)
                        item.Checked = true;
                    channelMenu.DropDownItems.Add(item);
                }
            }
            else
            {
                foreach (var group in _channelGroups)
                {
                    var groupItem = new ToolStripMenuItem(group.Name);
                    foreach (var ch in group.Channels)
                    {
                        var chItem = new ToolStripMenuItem(ch.Name, null, (s, e) => PlayChannel(screenIndex, ch));
                        if (_channels[screenIndex]?.Name == ch.Name)
                            chItem.Checked = true;
                        groupItem.DropDownItems.Add(chItem);
                    }
                    channelMenu.DropDownItems.Add(groupItem);
                }
            }
            menu.Items.Add(channelMenu);

            var channelNav = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_ChannelNav")?.ToString() ?? "频道切换");
            channelNav.DropDownItems.Add(new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_PrevChannel")?.ToString() ?? "上一频道", null, (s, e) => PrevChannel(screenIndex)));
            channelNav.DropDownItems.Add(new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_NextChannel")?.ToString() ?? "下一频道", null, (s, e) => NextChannel(screenIndex)));
            menu.Items.Add(channelNav);

            // Source switching submenu
            var sourceMenu = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_SwitchSource")?.ToString() ?? "切换源");
            var currentChannel = _channels[screenIndex];
            if (currentChannel != null && currentChannel.Sources.Count > 0)
            {
                for (int i = 0; i < currentChannel.Sources.Count; i++)
                {
                    var src = currentChannel.Sources[i];
                    var srcLabel = string.IsNullOrEmpty(src.Name) ? $"源 {i + 1}" : src.Name;
                    int sourceIdx = i; // Capture value, not reference
                    // Use screenIndex to re-fetch channel at click time (not menu open time)
                    var item = new ToolStripMenuItem(srcLabel, null, (s, e) => PlaySourceByIndex(screenIndex, sourceIdx));
                    if (i == _sourceIndexes[screenIndex])
                        item.Checked = true;
                    sourceMenu.DropDownItems.Add(item);
                }
            }
            else
            {
                sourceMenu.Enabled = false;
            }
            menu.Items.Add(sourceMenu);

            var ratioMenu = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_AspectRatio")?.ToString() ?? "画面比例");
            var ratios = new (string label, string value)[] { 
                (System.Windows.Application.Current.FindResource("MultiScreen_AspectDefault")?.ToString() ?? "默认", "default"), 
                ("16:9", "16:9"), 
                ("4:3", "4:3"), 
                (System.Windows.Application.Current.FindResource("MultiScreen_AspectStretch")?.ToString() ?? "拉伸", "stretch"), 
                (System.Windows.Application.Current.FindResource("MultiScreen_AspectFill")?.ToString() ?? "填充", "fill"), 
                (System.Windows.Application.Current.FindResource("MultiScreen_AspectCrop")?.ToString() ?? "裁剪", "crop") 
            };
            foreach (var (label, value) in ratios)
            {
                var ratioItem = new ToolStripMenuItem(label, null, (s, e) => SetAspectRatio(screenIndex, value));
                ratioMenu.DropDownItems.Add(ratioItem);
            }
            menu.Items.Add(ratioMenu);

            menu.Items.Add(new ToolStripSeparator());

            var closeItem = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_CloseThisScreen")?.ToString() ?? "关闭此屏幕", null, (s, e) => CloseScreen(screenIndex));
            menu.Items.Add(closeItem);

            var resetAllItem = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_ResetAll")?.ToString() ?? "全部重置", null, (s, e) => ResetAll(screenIndex));
            menu.Items.Add(resetAllItem);

            menu.Items.Add(new ToolStripSeparator());

            if (_isFullscreen)
            {
                var exitFullscreenItem = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_ExitFullscreen")?.ToString() ?? "退出全屏", null, (s, e) => ExitFullscreen());
                menu.Items.Add(exitFullscreenItem);
            }

            var exitItem = new ToolStripMenuItem(System.Windows.Application.Current.FindResource("MultiScreen_ExitMultiScreen")?.ToString() ?? "退出多屏", null, (s, e) => Close());
            menu.Items.Add(exitItem);

            menu.Show(_panels[screenIndex], position);
        }

        /// <summary>Shows the decoder mpv actually uses for this tile (hardware name or software).</summary>
        private string FormatDecodeStatus(int screenIndex)
        {
            string value;
            var hwdecCurrent = _players[screenIndex]?.GetMultiScreenHwdecCurrent();
            if (_decodeFallback[screenIndex])
            {
                value = Res("MultiScreen_DecodeSoftwareFallback", "软件（已回退）");
            }
            else if (MpvInterop.IsSoftwareHwdec(hwdecCurrent))
            {
                value = Res("MultiScreen_DecodeSoftware", "软件");
            }
            else
            {
                value = string.Format(Res("MultiScreen_DecodeHardware", "硬件（{0}）"), hwdecCurrent!.Trim());
            }
            return string.Format(Res("MultiScreen_DecodeStatus", "解码：{0}"), value);
        }

        private static string Res(string key, string fallback)
            => System.Windows.Application.Current.FindResource(key)?.ToString() ?? fallback;

        private IReadOnlyList<Channel> GetChannelList()
        {
            if (_getChannelsCallback != null)
            {
                return _getChannelsCallback();
            }
            return Array.Empty<Channel>();
        }

        private void CreatePlayers()
        {
            Logger.Info($"[MultiScreen] 创建多屏播放器 screens={_screenCount} decodeMode={_multiScreenDecodeMode} sessionSoftwareFallback={_sessionSoftwareFallback} volume={_volume:0}");
            // Loaded can fire again when the element is re-attached to the visual tree; releasing the old
            // instances first keeps their decoder/network threads and wid windows from leaking.
            for (int i = 0; i < _screenCount; i++)
            {
                try { _players[i]?.Dispose(); } catch { }
                _players[i] = null;
            }

            _multiScreenDecodeMode = MultiScreenDecodeOptions.Normalize(AppSettings.Current.MultiScreenDecoder);
            for (int i = 0; i < _screenCount; i++)
            {
                _decodeFallback[i] = false;
                _decodeGuards[i].ResetSession();
                _hardwareRequested[i] = !string.Equals(
                    MpvInterop.ResolveMultiScreenHwdec(_multiScreenDecodeMode, AppSettings.Current.Decoder),
                    "no",
                    StringComparison.OrdinalIgnoreCase);
                if (_sessionSoftwareFallback) _hardwareRequested[i] = false;

                var mpv = new MpvInterop($"multi{i + 1}");
                mpv.Create();
                mpv.SetSettings(AppSettings.Current);
                mpv.ConfigureMultiScreen(_sessionSoftwareFallback ? MultiScreenDecodeOptions.Software : _multiScreenDecodeMode);
                mpv.SetWid(_panels[i].Handle);
                mpv.Initialize();
                // Multi-screen uses larger cache for stability when network is stressed
                mpv.SetString("cache", "yes");
                mpv.SetString("cache-secs", "10");
                mpv.SetString("demuxer-max-bytes", "512MiB");
                mpv.SetString("demuxer-max-back-bytes", "256MiB");
                mpv.SetVolume(_volume);
                mpv.Mute(true);
                _players[i] = mpv;
            }
        }

        private void PlayChannel(int screenIndex, Channel channel)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;

            _channels[screenIndex] = channel;
            _sourceIndexes[screenIndex] = 0;
            CancelPendingReconnect(screenIndex);
            _reconnectAttempts[screenIndex] = 0;
            var url = channel.Sources.Count > 0 ? ResolveProtectedPlaybackUrl(channel, channel.Sources[0].Url) : null;
            if (url != null)
            {
                Logger.Info($"[MultiScreen] 屏幕切换频道 screen={screenIndex + 1} channel={channel.Name} source=1/{channel.Sources.Count} url={url}");
                _playRequested[screenIndex] = true;
                EnsureDecodePolicyForLoad(screenIndex);
                var loadStartedUtc = DateTime.UtcNow;
                _healthMonitors[screenIndex].OnLoadStarted(loadStartedUtc);
                _decodeGuards[screenIndex].OnLoadStarted(loadStartedUtc);
                _players[screenIndex]?.LoadFile(url);
            }
            else
            {
                Logger.Warn($"[MultiScreen] 屏幕切换频道被拦截 reason={(channel.Sources.Count > 0 ? "protected_gateway_credential" : "no_source")} screen={screenIndex + 1} channel={channel.Name} url={(channel.Sources.Count > 0 ? channel.Sources[0].Url : "")}");
                _playRequested[screenIndex] = false;
                _healthMonitors[screenIndex].Reset();
            }

            if (_numberLabels[screenIndex] != null)
            {
                _numberLabels[screenIndex].Visible = false;
            }

            if (_focusedIndex == -1)
            {
                SetFocus(screenIndex);
            }
        }

        private void TogglePlayPause(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            var player = _players[screenIndex];
            if (player == null) return;
            var paused = player.GetMultiScreenPlaybackSnapshot().Paused;
            player.Pause(!paused);
            Logger.Info($"[MultiScreen] 屏幕播放暂停 screen={screenIndex + 1} paused={!paused} channel={_channels[screenIndex]?.Name ?? ""}");
        }

        private void Stop(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            // A user-requested stop must not be undone by the health monitor's auto-reconnect.
            CancelPendingReconnect(screenIndex);
            _playRequested[screenIndex] = false;
            _healthMonitors[screenIndex].Reset();
            _players[screenIndex]?.Stop();
            Logger.Info($"[MultiScreen] 屏幕停止播放 screen={screenIndex + 1} channel={_channels[screenIndex]?.Name ?? ""}");
        }

        private void ToggleMute(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            var current = _players[screenIndex]?.GetString("mute");
            var isMuted = string.Equals(current, "yes", StringComparison.OrdinalIgnoreCase);
            _players[screenIndex]?.Mute(!isMuted);
            Logger.Info($"[MultiScreen] 屏幕静音切换 screen={screenIndex + 1} muted={!isMuted} channel={_channels[screenIndex]?.Name ?? ""}");
        }

        private void AdjustVolume(int screenIndex, int delta)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            _volume = Math.Max(0, Math.Min(100, _volume + delta));
            ApplyVolumeToAllPlayers();
            Logger.Info($"[MultiScreen] 多屏音量调整 screen={screenIndex + 1} delta={delta} volume={_volume:0} channel={_channels[screenIndex]?.Name ?? ""}");
        }

        /// <summary>Keeps every tile on the same shared volume so the menu value always matches what is heard.</summary>
        private void ApplyVolumeToAllPlayers()
        {
            for (int i = 0; i < _screenCount; i++)
            {
                try { _players[i]?.SetVolume(_volume); } catch { }
            }
        }

        private void SetAspectRatio(int screenIndex, string ratio)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            _players[screenIndex]?.SetAspectRatio(ratio);
            Logger.Info($"[MultiScreen] 屏幕切换画面比例 screen={screenIndex + 1} ratio={ratio} channel={_channels[screenIndex]?.Name ?? ""}");
        }

        private void PrevChannel(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            var current = _channels[screenIndex];
            var all = GetChannelList().ToList();
            if (all.Count == 0) return;
            
            int idx = current != null ? all.IndexOf(current) : -1;
            int prevIdx = idx <= 0 ? all.Count - 1 : idx - 1;
            Logger.Debug($"[MultiScreen] 屏幕切换上一频道 screen={screenIndex + 1} current={current?.Name ?? ""} target={all[prevIdx].Name}");
            PlayChannel(screenIndex, all[prevIdx]);
        }

        private void NextChannel(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            var current = _channels[screenIndex];
            var all = GetChannelList().ToList();
            if (all.Count == 0) return;

            int idx = current != null ? all.IndexOf(current) : -1;
            int nextIdx = idx >= all.Count - 1 ? 0 : idx + 1;
            Logger.Debug($"[MultiScreen] 屏幕切换下一频道 screen={screenIndex + 1} current={current?.Name ?? ""} target={all[nextIdx].Name}");
            PlayChannel(screenIndex, all[nextIdx]);
        }

        private void PrevSource(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            var channel = _channels[screenIndex];
            if (channel == null || channel.Sources.Count <= 1) return;

            int currentIdx = _sourceIndexes[screenIndex];
            int prevIdx = currentIdx <= 0 ? channel.Sources.Count - 1 : currentIdx - 1;
            PlaySource(screenIndex, channel, prevIdx);
        }

        private void NextSource(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            var channel = _channels[screenIndex];
            if (channel == null || channel.Sources.Count <= 1) return;

            int currentIdx = _sourceIndexes[screenIndex];
            int nextIdx = currentIdx >= channel.Sources.Count - 1 ? 0 : currentIdx + 1;
            PlaySource(screenIndex, channel, nextIdx);
        }

        private void PlaySource(int screenIndex, Channel channel, int sourceIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            if (sourceIndex < 0 || sourceIndex >= channel.Sources.Count) return;

            _sourceIndexes[screenIndex] = sourceIndex;
            CancelPendingReconnect(screenIndex);
            _reconnectAttempts[screenIndex] = 0;
            var url = ResolveProtectedPlaybackUrl(channel, channel.Sources[sourceIndex].Url);
            if (url != null)
            {
                Logger.Info($"[MultiScreen] 屏幕切换播放源 screen={screenIndex + 1} channel={channel.Name} source={sourceIndex + 1}/{channel.Sources.Count} url={url}");
                _playRequested[screenIndex] = true;
                EnsureDecodePolicyForLoad(screenIndex);
                var loadStartedUtc = DateTime.UtcNow;
                _healthMonitors[screenIndex].OnLoadStarted(loadStartedUtc);
                _decodeGuards[screenIndex].OnLoadStarted(loadStartedUtc);
                _players[screenIndex]?.LoadFile(url);
            }
            else
            {
                Logger.Warn($"[MultiScreen] 屏幕切换播放源被拦截 reason=protected_gateway_credential screen={screenIndex + 1} channel={channel.Name} source={sourceIndex + 1}/{channel.Sources.Count} url={channel.Sources[sourceIndex].Url}");
                _playRequested[screenIndex] = false;
                _healthMonitors[screenIndex].Reset();
            }
        }

        // Helper that re-fetches channel at click time (not menu open time)
        private void PlaySourceByIndex(int screenIndex, int sourceIndex)
        {
            var channel = _channels[screenIndex];
            if (channel != null)
                PlaySource(screenIndex, channel, sourceIndex);
        }

        private void CloseScreen(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            CancelPendingReconnect(screenIndex);
            _playRequested[screenIndex] = false;
            _healthMonitors[screenIndex].Reset();
            _players[screenIndex]?.Stop();
            _players[screenIndex]?.Mute(true);
            Logger.Info($"[MultiScreen] 关闭单个屏幕 screen={screenIndex + 1} channel={_channels[screenIndex]?.Name ?? ""}");
            _channels[screenIndex] = null;
            if (_numberLabels[screenIndex] != null)
            {
                _numberLabels[screenIndex].Visible = true;
            }
        }

        private void ResetAll(int currentIndex)
        {
            for (int i = 0; i < _screenCount; i++)
            {
                CancelPendingReconnect(i);
                _playRequested[i] = false;
                _healthMonitors[i].Reset();
                _players[i]?.Stop();
                _channels[i] = null;
                if (_numberLabels[i] != null)
                {
                    _numberLabels[i].Visible = true;
                }
            }
            _focusedIndex = -1;
            if (currentIndex >= 0 && currentIndex < _screenCount)
            {
                SetFocus(currentIndex);
            }
            Logger.Info($"[MultiScreen] 重置全部屏幕 screens={_screenCount} current={currentIndex + 1}");
        }

        private void SetFocus(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;

            if (_focusedIndex != screenIndex)
            {
                Logger.Debug($"[MultiScreen] 切换焦点屏幕 screen={screenIndex + 1} previous={_focusedIndex + 1}");
            }
            if (_focusedIndex >= 0 && _focusedIndex < _screenCount && _borders[_focusedIndex] != null)
            {
                _borders[_focusedIndex].BorderThickness = new Thickness(1);
                _borders[_focusedIndex].BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(180, 255, 255, 255));
                if (_players[_focusedIndex] != null)
                    _players[_focusedIndex].Mute(true);
            }

            _focusedIndex = screenIndex;
            if (_focusedIndex >= 0 && _focusedIndex < _screenCount && _borders[_focusedIndex] != null)
            {
                _borders[_focusedIndex].BorderThickness = new Thickness(2);
                _borders[_focusedIndex].BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 215, 0));
                if (_players[_focusedIndex] != null)
                    _players[_focusedIndex].Mute(false);
            }
        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape && WindowStyle == WindowStyle.None)
            {
                ExitFullscreen();
                e.Handled = true;
                return;
            }

            if (_focusedIndex < 0) return;

            switch (e.Key)
            {
                case Key.Up:
                    PrevChannel(_focusedIndex);
                    e.Handled = true;
                    break;
                case Key.Down:
                    NextChannel(_focusedIndex);
                    e.Handled = true;
                    break;
                case Key.Left:
                    PrevSource(_focusedIndex);
                    e.Handled = true;
                    break;
                case Key.Right:
                    NextSource(_focusedIndex);
                    e.Handled = true;
                    break;
                case Key.D1: SelectScreen(0); e.Handled = true; break;
                case Key.D2: SelectScreen(1); e.Handled = true; break;
                case Key.D3: SelectScreen(2); e.Handled = true; break;
                case Key.D4: SelectScreen(3); e.Handled = true; break;
                case Key.D5: SelectScreen(4); e.Handled = true; break;
                case Key.D6: SelectScreen(5); e.Handled = true; break;
                case Key.D7: SelectScreen(6); e.Handled = true; break;
                case Key.D8: SelectScreen(7); e.Handled = true; break;
                case Key.D9: SelectScreen(8); e.Handled = true; break;
            }
        }

        private void SelectScreen(int screenIndex)
        {
            if (screenIndex < 0 || screenIndex >= _screenCount) return;
            SetFocus(screenIndex);
        }

        private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            ToggleMaximize();
        }

        private void BtnMin_Click(object sender, RoutedEventArgs e)
        {
            WindowState = System.Windows.WindowState.Minimized;
            Logger.Info("[MultiScreen] 最小化多屏窗口");
        }

        private void BtnMax_Click(object sender, RoutedEventArgs e)
        {
            if (_isFullscreen)
            {
                ExitFullscreen();
            }
            else
            {
                ToggleMaximize();
            }
        }

        private void ToggleMaximize()
        {
            if (WindowState == System.Windows.WindowState.Maximized)
                WindowState = System.Windows.WindowState.Normal;
            else
                WindowState = System.Windows.WindowState.Maximized;
            Logger.Info($"[MultiScreen] 切换多屏窗口最大化 state={WindowState}");
        }

        private void BtnFullscreen_Click(object sender, RoutedEventArgs e)
        {
            if (_isFullscreen)
            {
                ExitFullscreen();
            }
            else
            {
                EnterFullscreen();
            }
        }

        private void EnterFullscreen()
        {
            _isFullscreen = true;
            _previousWindowState = WindowState;
            _previousRestoreBounds = new System.Windows.Rect(Left, Top, Width, Height);
            _previousWindowStyle = WindowStyle;
            _previousResizeMode = ResizeMode;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            var screen = WF.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            Left = screen.Bounds.Left;
            Top = screen.Bounds.Top;
            Width = screen.Bounds.Width;
            Height = screen.Bounds.Height;
            WindowState = System.Windows.WindowState.Normal;
            ShowInTaskbar = false;
            TopBarBorder.Visibility = Visibility.Collapsed;

            StartMousePoll();
            Logger.Info($"[MultiScreen] 进入多屏全屏 screen={screen.Bounds.Left},{screen.Bounds.Top},{screen.Bounds.Width}x{screen.Bounds.Height} screens={_screenCount}");
        }

        private void StartMousePoll()
        {
            _mousePollTimer?.Stop();
            _mousePollTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _mousePollTimer.Tick += (s, e) => PollMousePosition();
            _mousePollTimer.Start();
        }

        private void StopMousePoll()
        {
            _mousePollTimer?.Stop();
            _mousePollTimer = null;
        }

        private void PollMousePosition()
        {
            if (!_isFullscreen) return;

            var mousePos = WF.Control.MousePosition;
            var topBarRect = new System.Drawing.Rectangle(
                (int)Left, (int)Top, (int)Width, 28);

            if (topBarRect.Contains(mousePos))
            {
                TopBarBorder.Visibility = Visibility.Visible;
                _topBarTimer?.Stop();
            }
            else if (TopBarBorder.Visibility == Visibility.Visible)
            {
                TopBarBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void ExitFullscreen()
        {
            _isFullscreen = false;
            StopMousePoll();
            // Restore the style the window had before the switch: the window is chromeless by design
            // (WindowStyle="None" + its own title bar), and giving it SingleBorderWindow here would make
            // Windows draw its own caption - a second set of minimize/maximize/close buttons plus the
            // caption border - on top of that title bar.
            WindowStyle = _previousWindowStyle;
            ResizeMode = _previousResizeMode;
            WindowState = _previousWindowState;
            Left = _previousRestoreBounds.Left;
            Top = _previousRestoreBounds.Top;
            Width = _previousRestoreBounds.Width;
            Height = _previousRestoreBounds.Height;
            ShowInTaskbar = true;
            TopBarBorder.Visibility = Visibility.Visible;
            Logger.Info($"[MultiScreen] 退出多屏全屏 windowState={_previousWindowState} bounds={_previousRestoreBounds.Left},{_previousRestoreBounds.Top},{_previousRestoreBounds.Width:0}x{_previousRestoreBounds.Height:0}");
        }

        private System.Windows.WindowState _previousWindowState = System.Windows.WindowState.Normal;
        private System.Windows.Rect _previousRestoreBounds;
        private WindowStyle _previousWindowStyle = System.Windows.WindowStyle.None;
        private ResizeMode _previousResizeMode = System.Windows.ResizeMode.CanResize;

        [DllImport("user32.dll")]
        private static extern int SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_HIDEWINDOW = 0x0080;

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Logger.Info("[MultiScreen] 点击关闭多屏窗口");
            Close();
        }

        public void Cleanup()
        {
            // Timers must stop with the window: the 5s reconnect timer and the 50ms mouse poll otherwise
            // keep running (and keep this window alive) after it is closed.
            try { _reconnectTimer?.Stop(); _reconnectTimer = null; } catch { }
            try { _mousePollTimer?.Stop(); _mousePollTimer = null; } catch { }
            try { _topBarTimer?.Stop(); _topBarTimer = null; } catch { }

            for (int i = 0; i < _screenCount; i++)
            {
                CancelPendingReconnect(i);
                try { _players[i]?.Dispose(); } catch { }
                _players[i] = null;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            Cleanup();
            Logger.Info($"[MultiScreen] 多屏窗口已关闭 screens={_screenCount}");
            base.OnClosed(e);
        }
    }
}
