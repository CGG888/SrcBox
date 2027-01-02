using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using UserControl = System.Windows.Controls.UserControl;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Channel = LibmpvIptvClient.Models.Channel;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using WriteableBitmap = System.Windows.Media.Imaging.WriteableBitmap;
using WindowsFormsHost = System.Windows.Forms.Integration.WindowsFormsHost;
using FormsPanel = System.Windows.Forms.Panel;
using FormsColor = System.Drawing.Color;
using FormsDockStyle = System.Windows.Forms.DockStyle;
using FormsMouseButtons = System.Windows.Forms.MouseButtons;

namespace LibmpvIptvClient.Controls.Components
{
    /// <summary>Presentation-only 6/9 tile grid for Browse mode. All scheduling lives in BrowseSession.</summary>
    public partial class BrowseGridView : UserControl
    {
        private sealed class Tile
        {
            public int Index;
            public Button Button = null!;
            public Grid ButtonContent = null!;
            public Image Image = null!;
            public TextBlock ChannelName = null!;
            public TextBlock StateText = null!;
            public TextBlock NumberText = null!;
            public Border StateDot = null!;
            public Border LoadingVeil = null!;
            public StackPanel LoadingPanel = null!;
            public ProgressBar LoadingBar = null!;
            public Border UnavailableVeil = null!;
            public TextBlock UnavailableText = null!;
            public Border ActiveOutline = null!;
            public WriteableBitmap? FrameBitmap;
            public WindowsFormsHost? VideoHost;
            public FormsPanel? VideoPanel;
            public bool HasFrame;
            public bool IsVideoTile => VideoPanel != null;
            public string? StatusMessage;
            public BrowseSlotState State = BrowseSlotState.Empty;
            public Channel? Channel;
            public int PlaylistIndex = -1;
        }

        private readonly List<Tile> _tiles = new();
        private int _activeIndex = -1;
        private int _playlistCount;
        private BrowsePlaybackMode _playbackMode = BrowsePlaybackMode.Thumbnails;
        private int _dwellSeconds = BrowseSession.DefaultDwellSeconds;
        private bool _fallbackNotice;
        private static string L(string key, string fallback) => Localizer.S(key, fallback);
        private static string F(string key, string fallback, params object[] args)
            => string.Format(CultureInfo.CurrentCulture, L(key, fallback), args);

        public event Action<int>? TileClicked;
        public event Action<int, bool>? TileHoverChanged;
        public event Action? ExitClicked;

        public BrowseGridView()
        {
            InitializeComponent();
        }

        private static SolidColorBrush FrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static readonly Brush MutedText = FrozenBrush(Color.FromRgb(0xB5, 0xBE, 0xB7));
        private static readonly Brush LiveText = FrozenBrush(Color.FromRgb(0x5F, 0xE0, 0x7D));
        private static readonly Brush WarnText = FrozenBrush(Color.FromRgb(0xF0, 0xA8, 0x70));
        private static readonly Brush DimText = FrozenBrush(Color.FromRgb(0x75, 0x80, 0x78));
        private static readonly Brush TileBorderIdle = FrozenBrush(Color.FromRgb(0x2A, 0x30, 0x2C));
        private static readonly Brush TileBorderUnavailable = FrozenBrush(Color.FromRgb(0x56, 0x3E, 0x36));

        public void Configure(int gridSize, IReadOnlyList<Channel> channels)
            => Configure(gridSize, channels, BrowsePlaybackMode.Thumbnails, BrowseSession.DefaultDwellSeconds, false);

        /// <summary>Builds the full 6 or 9 cell layout. Extra cells stay visible as empty placeholders.</summary>
        public void Configure(
            int gridSize,
            IReadOnlyList<Channel> channels,
            BrowsePlaybackMode playbackMode,
            int dwellSeconds,
            bool fallbackNotice = false,
            bool videoOutput = false)
        {
            TileHost.Children.Clear();
            TileHost.RowDefinitions.Clear();
            TileHost.ColumnDefinitions.Clear();
            _tiles.Clear();
            _activeIndex = -1;
            _playlistCount = channels?.Count ?? 0;
            _playbackMode = playbackMode;
            _dwellSeconds = Math.Max(1, dwellSeconds);
            _fallbackNotice = fallbackNotice;

            int columns = 3;
            int rows = gridSize <= 6 ? 2 : 3;
            for (int r = 0; r < rows; r++) TileHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            for (int c = 0; c < columns; c++) TileHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            // Keep a slim visual gutter of 8px without collapsing the star rows/columns.
            for (int c = 0; c < columns; c++) TileHost.ColumnDefinitions[c].Width = new GridLength(1, GridUnitType.Star);

            for (int i = 0; i < gridSize; i++)
            {
                int row = i / columns;
                int col = i % columns;
                var tile = BuildTile(i, channels != null && i < channels.Count ? channels[i] : null, videoOutput);
                if (tile.Channel != null) tile.PlaylistIndex = i;
                tile.Button.Margin = new Thickness(col == 0 ? 0 : 4, row == 0 ? 0 : 4, col == columns - 1 ? 0 : 4, row == rows - 1 ? 0 : 4);
                Grid.SetRow(tile.Button, row);
                Grid.SetColumn(tile.Button, col);
                Grid.SetRow(tile.ActiveOutline, row);
                Grid.SetColumn(tile.ActiveOutline, col);
                tile.ActiveOutline.Margin = tile.Button.Margin;
                TileHost.Children.Add(tile.Button);
                TileHost.Children.Add(tile.ActiveOutline);
                _tiles.Add(tile);
                ApplyState(tile);
            }
            RefreshChrome();
            Logger.Debug($"[Browse] 构建浏览网格 grid={gridSize} channels={_playlistCount} mode={playbackMode} dwell={_dwellSeconds}s videoOutput={videoOutput} fallback={fallbackNotice}");
        }

        /// <summary>Channel currently displayed by a tile; used so a click plays exactly what the user saw.</summary>
        public Channel? GetChannel(int tileIndex)
            => tileIndex >= 0 && tileIndex < _tiles.Count ? _tiles[tileIndex].Channel : null;

        /// <summary>Native window handle that a video preview decoder renders into for the given tile.</summary>
        public IntPtr GetVideoSurfaceHandle(int tileIndex)
            => tileIndex >= 0 && tileIndex < _tiles.Count ? _tiles[tileIndex].VideoPanel?.Handle ?? IntPtr.Zero : IntPtr.Zero;

        private Tile BuildTile(int index, Channel? channel, bool videoOutput = false)
        {
            var tile = new Tile { Index = index, Channel = channel, State = channel == null ? BrowseSlotState.Empty : BrowseSlotState.Pending };
            var image = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
            // Captured preview frames are already small; linear scaling avoids the expensive
            // HighQuality resampling on every frame update.
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);
            tile.Image = image;

            var numberBadge = new Border
            {
                Background = FrozenBrush(Color.FromArgb(0xB8, 0x08, 0x0A, 0x09)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10),
                IsHitTestVisible = false
            };
            tile.NumberText = new TextBlock
            {
                Text = (index + 1).ToString(),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            numberBadge.Child = tile.NumberText;

            var footer = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = new LinearGradientBrush(
                    Color.FromArgb(0x00, 0x05, 0x07, 0x06),
                    Color.FromArgb(0xE8, 0x05, 0x07, 0x06),
                    new System.Windows.Point(0, 0), new System.Windows.Point(0, 1)),
                Padding = new Thickness(13, 22, 13, 9),
                IsHitTestVisible = false
            };
            var footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tile.ChannelName = new TextBlock
            {
                Text = channel?.Name ?? L("Browse_NoChannel", "暂无频道"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = channel == null ? DimText : Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var statePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            tile.StateDot = new Border
            {
                Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                Background = MutedText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0)
            };
            tile.StateText = new TextBlock
            {
                FontSize = 11, Foreground = MutedText, VerticalAlignment = VerticalAlignment.Center
            };
            statePanel.Children.Add(tile.StateDot);
            statePanel.Children.Add(tile.StateText);
            footerGrid.Children.Add(tile.ChannelName);
            footerGrid.Children.Add(statePanel);
            Grid.SetColumn(statePanel, 1);
            footer.Child = footerGrid;

            var content = new Grid { ClipToBounds = true };
            if (videoOutput && channel != null)
            {
                // Real video output renders into its own native child window. WPF overlays cannot
                // draw above that surface, so captions live in a dedicated footer row below it.
                content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var videoArea = new Grid { ClipToBounds = true };
                var host = new WindowsFormsHost();
                var panel = new FormsPanel { BackColor = FormsColor.Black, Dock = FormsDockStyle.Fill };
                host.Child = panel;
                panel.MouseClick += (_, args) =>
                {
                    if (args.Button == FormsMouseButtons.Left) TileClicked?.Invoke(index);
                };
                panel.MouseEnter += (_, _) => TileHoverChanged?.Invoke(index, true);
                panel.MouseLeave += (_, _) => TileHoverChanged?.Invoke(index, false);
                // Rotation freezes a tile by hiding this native host and showing a WPF snapshot in
                // its place. The image and badge sit behind the host so the live surface stays on
                // top while it is visible, and they become the visible picture once it is collapsed.
                videoArea.Children.Add(image);
                videoArea.Children.Add(numberBadge);
                videoArea.Children.Add(host);
                content.Children.Add(videoArea);
                Grid.SetRow(videoArea, 0);
                tile.VideoHost = host;
                tile.VideoPanel = panel;
            }
            else
            {
                content.Children.Add(image);
                content.Children.Add(numberBadge);
            }

            tile.LoadingVeil = new Border
            {
                Background = FrozenBrush(Color.FromArgb(0x66, 0x03, 0x04, 0x03)),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            tile.LoadingPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var spinner = new ProgressBar
            {
                IsIndeterminate = true, Width = 96, Height = 3,
                Foreground = FrozenBrush(Color.FromRgb(0x35, 0xC7, 0x59)),
                Background = FrozenBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 0, 9)
            };
            tile.LoadingBar = spinner;
            tile.LoadingPanel.Children.Add(spinner);
            tile.LoadingPanel.Children.Add(new TextBlock
            {
                Text = L("Browse_LoadingFrame", "正在加载预览…"), FontSize = 12, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            tile.LoadingVeil.Child = tile.LoadingPanel;
            content.Children.Add(tile.LoadingVeil);

            tile.UnavailableVeil = new Border
            {
                Background = FrozenBrush(Color.FromArgb(0x7A, 0x08, 0x07, 0x06)),
                Visibility = Visibility.Collapsed, IsHitTestVisible = false
            };
            var unavailablePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            unavailablePanel.Children.Add(new TextBlock
            {
                Text = "▣", FontSize = 24, Foreground = WarnText, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 7)
            });
            tile.UnavailableText = new TextBlock
            {
                Text = L("Browse_UnavailableFrame", "暂时无法预览"), FontSize = 12, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center
            };
            // A single TextBlock can only have one logical parent. Video tiles reparent this
            // caption into the footer stack below, so keep it out of the overlay panel there.
            if (!tile.IsVideoTile) unavailablePanel.Children.Add(tile.UnavailableText);
            unavailablePanel.Children.Add(new TextBlock
            {
                Text = L("Browse_UnavailableSub", "稍后会自动重试"), FontSize = 11, Foreground = MutedText, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0)
            });
            tile.UnavailableVeil.Child = unavailablePanel;

            if (tile.IsVideoTile)
            {
                // The native video surface covers the whole picture area, so failure details are
                // surfaced as a dedicated caption line beneath the tile footer instead of a veil.
                footer.VerticalAlignment = VerticalAlignment.Stretch;
                footer.Background = FrozenBrush(Color.FromRgb(0x0B, 0x0F, 0x0D));
                footer.Padding = new Thickness(12, 7, 12, 8);
                tile.UnavailableText.Text = L("Browse_UnavailableFrame", "暂时无法预览");
                tile.UnavailableText.Foreground = MutedText;
                tile.UnavailableText.FontSize = 11;
                tile.UnavailableText.TextTrimming = TextTrimming.CharacterEllipsis;
                tile.UnavailableText.HorizontalAlignment = HorizontalAlignment.Left;
                tile.UnavailableText.Visibility = Visibility.Collapsed;
                var footerStack = new StackPanel();
                footerStack.Children.Add(footer);
                footerStack.Children.Add(tile.UnavailableText);
                footerStack.Margin = new Thickness(8, 0, 8, 6);
                Grid.SetRow(footerStack, 1);
                content.Children.Add(footerStack);
            }
            else
            {
                content.Children.Add(tile.UnavailableVeil);
                content.Children.Add(footer);
            }
            tile.ButtonContent = content;

            var button = new Button
            {
                Content = content,
                Style = (Style)FindResource("BrowseTileStyle"),
                IsEnabled = channel != null,
                Tag = index,
                ToolTip = channel == null ? null : F("Browse_TooltipPlay", "播放 {0}", channel.Name)
            };
            button.Click += (_, _) => TileClicked?.Invoke(index);
            button.MouseEnter += (_, _) => TileHoverChanged?.Invoke(index, true);
            button.MouseLeave += (_, _) => TileHoverChanged?.Invoke(index, false);
            tile.Button = button;

            tile.ActiveOutline = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(2),
                BorderBrush = (Brush)FindResource("AccentBrush"),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            return tile;
        }

        /// <summary>Thread-safe entry point: callers marshal to the UI thread before invoking.</summary>
        public void ApplyUpdate(BrowseSlotUpdate update)
        {
            if (update.SlotIndex < 0 || update.SlotIndex >= _tiles.Count) return;
            var tile = _tiles[update.SlotIndex];
            bool channelChanged = false;
            if (update.Channel != null &&
                (!ReferenceEquals(tile.Channel, update.Channel) || tile.PlaylistIndex != update.PlaylistIndex))
            {
                // A recycled tile now belongs to a different channel. Drop the previous channel's
                // snapshot and captions together so a failure can never expose a mislabeled frame.
                channelChanged = true;
                tile.Channel = update.Channel;
                tile.PlaylistIndex = update.PlaylistIndex;
                tile.Image.Source = null;
                tile.FrameBitmap = null;
                tile.HasFrame = false;
                tile.ChannelName.Text = update.Channel.Name;
                tile.ChannelName.Foreground = Brushes.White;
                tile.Button.IsEnabled = true;
                tile.Button.ToolTip = F("Browse_TooltipPlay", "播放 {0}", update.Channel.Name);
                tile.UnavailableText.Text = L("Browse_UnavailableFrame", "暂时无法预览");
                tile.StatusMessage = null;
                Logger.Debug($"[Browse] 格子绑定频道 slot={tile.Index + 1} channel='{update.Channel.Name}' position={update.PlaylistIndex + 1}/{update.PlaylistCount}");
            }
            else if (update.PlaylistIndex >= 0 && tile.PlaylistIndex < 0)
            {
                tile.PlaylistIndex = update.PlaylistIndex;
            }
            if (update.PlaylistCount > 0) _playlistCount = update.PlaylistCount;
            var pixels = update.Pixels;
            bool frameChanged = false;
            if (pixels != null && update.FrameWidth > 0 && update.FrameHeight > 0)
            {
                try
                {
                    // Reuse one WriteableBitmap per tile and copy frames into it. This avoids creating
                    // (and finalizing) a new frozen bitmap for every preview frame.
                    var bitmap = tile.FrameBitmap;
                    if (bitmap == null || bitmap.PixelWidth != update.FrameWidth || bitmap.PixelHeight != update.FrameHeight)
                    {
                        bitmap = new WriteableBitmap(update.FrameWidth, update.FrameHeight, 96, 96, PixelFormats.Bgr32, null);
                        tile.FrameBitmap = bitmap;
                        tile.Image.Source = bitmap;
                    }
                    bitmap.WritePixels(
                        new Int32Rect(0, 0, update.FrameWidth, update.FrameHeight),
                        pixels, update.FrameWidth * 4, 0, 0);
                    frameChanged = !tile.HasFrame;
                    tile.HasFrame = true;
                }
                catch (Exception ex)
                {
                    Logger.Debug($"[Browse] 缩略图转换失败 slot={tile.Index + 1} error={ex.GetType().Name} message={ex.Message}");
                }
            }
            bool stateChanged = tile.State != update.State;
            tile.State = update.State;
            tile.StatusMessage = update.State == BrowseSlotState.Unavailable ? update.Message : null;
            if (stateChanged)
            {
                Logger.Debug($"[Browse] 格子状态变化 slot={tile.Index + 1} channel='{tile.Channel?.Name}' state={update.State} message='{update.Message ?? ""}'");
            }
            if (tile.IsVideoTile)
            {
                // Video tiles present frames straight from libmpv; only the slot state matters here.
                if (update.State == BrowseSlotState.Live) tile.HasFrame = true;
            }
            else if (update.State == BrowseSlotState.Unavailable && !string.IsNullOrWhiteSpace(update.Message))
            {
                tile.UnavailableText.Text = update.Message!;
            }
            // Continuous frames only repaint the bitmap; chrome updates are needed only when the
            // visual state, bound channel or frame availability actually changed.
            if (stateChanged || channelChanged || frameChanged)
            {
                ApplyState(tile);
                if (tile.Index == _activeIndex) UpdateSummary();
            }
        }

        public void SetActiveSlot(int index)
        {
            _activeIndex = index;
            Logger.Debug($"[Browse] 活动格切换 slot={(index >= 0 ? index + 1 : 0)}");
            foreach (var tile in _tiles) ApplyActive(tile);
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            if (_playbackMode == BrowsePlaybackMode.LiveWall)
            {
                int activeTiles = Math.Min(_tiles.Count, _playlistCount > 0 ? _playlistCount : _tiles.Count);
                TxtSummary.Text = F("Browse_LiveWallSummary", "{0} 路实时同看 · 每格停留 {1} 秒", activeTiles, _dwellSeconds);
                return;
            }
            if (_activeIndex >= 0 && _activeIndex < _tiles.Count)
            {
                var tile = _tiles[_activeIndex];
                int position = tile.PlaylistIndex >= 0 ? tile.PlaylistIndex + 1 : tile.Index + 1;
                int total = _playlistCount > 0 ? _playlistCount : _tiles.Count;
                TxtSummary.Text = F("Browse_RotatingSummary", "正在浏览 {0} / {1} · 每个频道停留 {2} 秒",
                    position, total, _dwellSeconds);
            }
            else if (_tiles.Count > 0)
            {
                TxtSummary.Text = _fallbackNotice
                    ? F("Browse_FallbackSummary", "已回退缩略图轮转 · 共 {0} 格", _tiles.Count)
                    : F("Browse_StartingSummary", "从第 1 个频道开始轮转 · 共 {0} 格", _tiles.Count);
            }
        }

        private void RefreshChrome()
        {
            TxtModeBadge.Text = _playbackMode == BrowsePlaybackMode.LiveWall
                ? L("Browse_ModeLiveWall", "实时同看")
                : L("Browse_ModeThumbnails", "轮转预览");
            if (_fallbackNotice && _playbackMode == BrowsePlaybackMode.Thumbnails)
            {
                TxtHint.Text = L("Browse_FallbackHint", "实时预览不可用，已自动回退缩略图轮转 · 点击任意画面播放");
                TxtHint.Foreground = WarnText;
            }
            else
            {
                TxtHint.Text = L("Browse_Hint", "点击任意画面，立即播放该频道");
                TxtHint.Foreground = FrozenBrush(Color.FromRgb(0x9A, 0xA6, 0x9D));
            }
            UpdateSummary();
        }

        /// <summary>Re-reads localized chrome and tile captions; called whenever the UI language may have changed.</summary>
        public void RefreshLocalization()
        {
            TxtTitle.Text = L("Browse_Entry", "浏览");
            TxtExit.Text = L("Browse_Exit", "退出浏览");
            BtnExitBrowse.ToolTip = L("Browse_ExitTooltip", "退出浏览并返回播放");
            RefreshChrome();
            foreach (var tile in _tiles)
            {
                if (tile.Channel == null)
                {
                    tile.ChannelName.Text = L("Browse_NoChannel", "暂无频道");
                    tile.Button.ToolTip = null;
                }
                else
                {
                    tile.ChannelName.Text = tile.Channel.Name;
                    tile.Button.ToolTip = F("Browse_TooltipPlay", "播放 {0}", tile.Channel.Name);
                }
                tile.UnavailableText.Text = L("Browse_UnavailableFrame", "暂时无法预览");
                ApplyState(tile);
            }
        }

        private void ApplyState(Tile tile)
        {
            bool video = tile.IsVideoTile;
            switch (tile.State)
            {
                case BrowseSlotState.Empty:
                    tile.StateText.Text = "";
                    tile.StateDot.Visibility = Visibility.Collapsed;
                    tile.StateText.Foreground = DimText;
                    tile.LoadingVeil.Visibility = Visibility.Collapsed;
                    tile.LoadingBar.IsIndeterminate = false;
                    tile.UnavailableVeil.Visibility = Visibility.Collapsed;
                    tile.Image.Opacity = 0.32;
                    tile.Button.BorderBrush = TileBorderIdle;
                    tile.Button.BorderThickness = new Thickness(1);
                    break;
                case BrowseSlotState.Pending:
                    tile.StateText.Text = L("Browse_Waiting", "等待浏览");
                    tile.StateDot.Visibility = Visibility.Visible;
                    tile.StateDot.Background = MutedText;
                    tile.StateText.Foreground = MutedText;
                    tile.LoadingVeil.Visibility = Visibility.Collapsed;
                    tile.LoadingBar.IsIndeterminate = false;
                    tile.UnavailableVeil.Visibility = Visibility.Collapsed;
                    tile.Image.Opacity = 0.5;
                    tile.Button.BorderBrush = TileBorderIdle;
                    tile.Button.BorderThickness = new Thickness(1);
                    break;
                case BrowseSlotState.Loading:
                    tile.StateText.Text = L("Browse_Loading", "加载中");
                    tile.StateDot.Visibility = Visibility.Visible;
                    tile.StateDot.Background = WarnText;
                    tile.StateText.Foreground = WarnText;
                    if (video)
                    {
                        // The native video surface is black until the first frame arrives; a WPF
                        // loading veil could not be drawn above it anyway, so keep the badge only.
                        tile.LoadingVeil.Visibility = Visibility.Collapsed;
                        tile.LoadingBar.IsIndeterminate = false;
                    }
                    else
                    {
                        tile.LoadingVeil.Visibility = Visibility.Visible;
                        tile.LoadingVeil.Opacity = tile.HasFrame ? 0.55 : 1;
                        tile.LoadingBar.IsIndeterminate = true;
                    }
                    tile.UnavailableVeil.Visibility = Visibility.Collapsed;
                    tile.Image.Opacity = 1;
                    tile.Button.BorderBrush = TileBorderIdle;
                    tile.Button.BorderThickness = new Thickness(1);
                    break;
                case BrowseSlotState.Live:
                    tile.StateText.Text = L("Browse_Live", "实时预览");
                    tile.StateDot.Visibility = Visibility.Visible;
                    tile.StateDot.Background = LiveText;
                    tile.StateText.Foreground = LiveText;
                    tile.LoadingVeil.Visibility = Visibility.Collapsed;
                    tile.LoadingBar.IsIndeterminate = false;
                    tile.UnavailableVeil.Visibility = Visibility.Collapsed;
                    tile.Image.Opacity = 1;
                    tile.Button.BorderBrush = TileBorderIdle;
                    tile.Button.BorderThickness = new Thickness(1);
                    break;
                case BrowseSlotState.Frozen:
                    tile.StateText.Text = video || tile.HasFrame ? L("Browse_Frozen", "已停留") : L("Browse_Waiting", "等待浏览");
                    tile.StateDot.Visibility = Visibility.Visible;
                    tile.StateDot.Background = MutedText;
                    tile.StateText.Foreground = MutedText;
                    tile.LoadingVeil.Visibility = Visibility.Collapsed;
                    tile.LoadingBar.IsIndeterminate = false;
                    tile.UnavailableVeil.Visibility = Visibility.Collapsed;
                    tile.Image.Opacity = tile.HasFrame ? 1 : 0.5;
                    tile.Button.BorderBrush = TileBorderIdle;
                    tile.Button.BorderThickness = new Thickness(1);
                    break;
                case BrowseSlotState.Unavailable:
                    tile.StateText.Text = video
                        ? L("Browse_Unavailable", "暂不可用")
                        : (tile.HasFrame ? L("Browse_UnavailableKeep", "暂不可用 · 保留上次画面") : L("Browse_Unavailable", "暂不可用"));
                    tile.StateDot.Visibility = Visibility.Visible;
                    tile.StateDot.Background = WarnText;
                    tile.StateText.Foreground = WarnText;
                    tile.LoadingVeil.Visibility = Visibility.Collapsed;
                    tile.LoadingBar.IsIndeterminate = false;
                    if (video)
                    {
                        // Failure details live below the video surface because WPF cannot overlay it.
                        tile.UnavailableVeil.Visibility = Visibility.Collapsed;
                        tile.UnavailableText.Text = string.IsNullOrWhiteSpace(tile.StatusMessage)
                            ? L("Browse_UnavailableFrame", "暂时无法预览")
                            : tile.StatusMessage!;
                    }
                    else
                    {
                        tile.UnavailableVeil.Visibility = Visibility.Visible;
                        tile.UnavailableVeil.Opacity = tile.HasFrame ? 0.62 : 1;
                        tile.Image.Opacity = tile.HasFrame ? 0.9 : 0.35;
                    }
                    tile.Button.BorderBrush = TileBorderUnavailable;
                    tile.Button.BorderThickness = new Thickness(1);
                    break;
            }
            if (video)
            {
                ApplyVideoSurface(tile);
                tile.UnavailableText.Visibility = tile.State == BrowseSlotState.Unavailable ? Visibility.Visible : Visibility.Collapsed;
            }
            ApplyActive(tile);
        }

        /// <summary>
        /// Native video output is an airspace surface: no WPF element can be drawn above it. A tile
        /// therefore shows either the native host (loading or live playback) or the WPF snapshot, never both.
        /// </summary>
        private static void ApplyVideoSurface(Tile tile)
        {
            if (!tile.IsVideoTile || tile.VideoHost == null) return;
            bool showNative = tile.State == BrowseSlotState.Loading || tile.State == BrowseSlotState.Live;
            bool showSnapshot = !showNative && tile.HasFrame;
            tile.VideoHost.Visibility = showNative ? Visibility.Visible : Visibility.Collapsed;
            tile.Image.Visibility = showSnapshot ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ApplyActive(Tile tile)
        {
            bool active = tile.Index == _activeIndex && tile.Channel != null &&
                          (tile.State == BrowseSlotState.Live || tile.State == BrowseSlotState.Loading || tile.State == BrowseSlotState.Unavailable);
            if (active)
            {
                tile.ActiveOutline.Visibility = Visibility.Visible;
                tile.ActiveOutline.Opacity = 1;
                // Frame is the primary cue; the amber loading state must not look like a live green badge.
                if (tile.State == BrowseSlotState.Loading)
                    tile.ActiveOutline.BorderBrush = (Brush)FindResource("AccentBrush");
            }
            else
            {
                tile.ActiveOutline.Opacity = 1;
                tile.ActiveOutline.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnExitBrowse_Click(object sender, RoutedEventArgs e)
        {
            ExitClicked?.Invoke();
        }
    }

}
