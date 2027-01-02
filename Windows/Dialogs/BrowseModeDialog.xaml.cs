using System.Windows;
using System.Windows.Input;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient
{
    /// <summary>Asks for the browse grid size before entering the in-player rotation.</summary>
    public partial class BrowseModeDialog : Window
    {
        public int SelectedGridSize { get; private set; }
        public string SelectedScopeGroup { get; private set; } = "";

        public BrowseModeDialog(
            PlaybackSettings? settings = null,
            System.Collections.Generic.IEnumerable<string>? groups = null)
        {
            InitializeComponent();
            string S(string key, string fallback) => Localizer.S(key, fallback);
            var current = settings ?? AppSettings.Current ?? new PlaybackSettings();
            Title = S("Browse_DialogTitle", "浏览频道");
            TxtDialogTitle.Text = Title;
            TxtDialogSubtitle.Text = S("Browse_DialogSubtitle", "选择宫格布局，从第 1 个频道开始依次预览");
            TxtSixTitle.Text = S("Browse_SixTitle", "六宫格");
            TxtSixDesc.Text = S("Browse_SixDesc", "2 行 × 3 列，每个画面更大");
            TxtNineTitle.Text = S("Browse_NineTitle", "九宫格");
            TxtNineDesc.Text = S("Browse_NineDesc", "3 行 × 3 列，一次看更多");
            BtnCancel.Content = S("Browse_Cancel", "取消");
            TxtScopeLabel.Text = S("Browse_ScopeLabel", "浏览范围");
            var mode = current.BrowsePlayback == BrowsePlaybackMode.LiveWall
                ? BrowsePlaybackMode.LiveWall
                : BrowsePlaybackMode.Thumbnails;
            var audio = BrowseAudioPlan.For(current, mode);
            string modeSummary;
            int summaryVolume;
            if (mode == BrowsePlaybackMode.LiveWall)
            {
                modeSummary = audio.HoverAudible
                    ? S("Browse_ModeSummary_LiveWallAudio", "多格实时同看 · 每格停留 {0} 秒 · 悬停出声（音量 {1}%）")
                    : S("Browse_ModeSummary_LiveWall", "多格实时同看 · 每格停留 {0} 秒 · 固定静音");
                summaryVolume = audio.HoverVolume;
            }
            else
            {
                modeSummary = audio.RotationAudible
                    ? S("Browse_ModeSummary_RotationAudio", "单路依次轮转 · 每格停留 {0} 秒 · 轮转出声（音量 {1}%）")
                    : S("Browse_ModeSummary_Thumbnails", "单路依次轮转 · 每格停留 {0} 秒 · 静音");
                summaryVolume = audio.RotationVolume;
            }
            TxtModeSummary.Text = string.Format(
                modeSummary,
                Math.Clamp(current.BrowseDwellSeconds, 1, 30),
                summaryVolume);
            CbScope.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = S("Browse_ScopeAll", "全部频道"), Tag = "" });
            foreach (var group in groups ?? System.Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(group)) continue;
                CbScope.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = group, Tag = group });
            }
            string saved = (current.BrowseScopeGroup ?? "").Trim();
            int selected = 0;
            for (int i = 1; i < CbScope.Items.Count; i++)
            {
                if (CbScope.Items[i] is System.Windows.Controls.ComboBoxItem item &&
                    string.Equals(item.Tag as string, saved, System.StringComparison.OrdinalIgnoreCase))
                {
                    selected = i;
                    break;
                }
            }
            CbScope.SelectedIndex = selected;
            Logger.Debug($"[Browse] 模式对话框加载 mode={mode} dwell={Math.Clamp(current.BrowseDwellSeconds, 1, 30)}s rotationAudio={audio.RotationAudible} hoverAudio={audio.HoverAudible} groups={CbScope.Items.Count - 1} scope='{saved}'");
            Loaded += (_, _) =>
            {
                try { ThemeHelper.ApplyTitleBarByTheme(this); } catch { }
                try { BtnNine.Focus(); } catch { }
            };
        }

        private void BtnSix_Click(object sender, RoutedEventArgs e) => Choose(6);
        private void BtnNine_Click(object sender, RoutedEventArgs e) => Choose(9);
        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Logger.Debug("[Browse] 模式对话框取消 action=cancel");
            DialogResult = false;
        }
        private void Choose(int size)
        {
            SelectedGridSize = size;
            SelectedScopeGroup = (CbScope.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "";
            Logger.Debug($"[Browse] 模式对话框确认 grid={size} scope='{SelectedScopeGroup}' action=confirm");
            DialogResult = true;
        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Logger.Debug("[Browse] 模式对话框取消 action=escape");
                DialogResult = false;
            }
        }

        private void DialogCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            var source = e.OriginalSource as System.Windows.DependencyObject;
            while (source != null && source != DialogCard)
            {
                if (source is System.Windows.Controls.Primitives.ButtonBase ||
                    source is System.Windows.Controls.ComboBox ||
                    source is System.Windows.Controls.Primitives.Selector ||
                    source is System.Windows.Controls.Primitives.TextBoxBase)
                {
                    return;
                }
                source = source is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(source)
                    : System.Windows.LogicalTreeHelper.GetParent(source);
            }
            if (source != null)
            {
                try { DragMove(); } catch { }
            }
        }
    }
}
