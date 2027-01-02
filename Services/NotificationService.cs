using System;
using System.Drawing;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public class NotificationService : IDisposable
    {
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static readonly Lazy<NotificationService> _lazy = new Lazy<NotificationService>(() => new NotificationService());
        public static NotificationService Instance => _lazy.Value;
        private readonly NotifyIcon _icon;
        private ContextMenuStrip _menu;
        private Action? _openMain;
        private Action? _openSettings;
        private Action? _exitApp;
        private Action? _openReminder;
        private Action? _openRecordingList;
        private Action? _openM3uManage;
        private Action<int>? _openMultiScreen;

        private NotificationService()
        {
            _icon = new NotifyIcon();
            try
            {
                var icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "srcbox.ico");
                if (File.Exists(icoPath)) _icon.Icon = new Icon(icoPath);
                if (_icon.Icon == null)
                {
                    var exe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
                    if (!string.IsNullOrEmpty(exe))
                    {
                        try { _icon.Icon = Icon.ExtractAssociatedIcon(exe); } catch (Exception ex) { Logger.Debug($"[App] 提取应用程序图标失败: reason={ex.Message} outcome=ignored"); }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[App] 初始化托盘图标资源失败，使用默认图标: reason={ex.Message} outcome=fallback");
            }
            _icon.Visible = true;
            _icon.Text = "SrcBox";
            _icon.DoubleClick += (s, e) =>
            {
                Logger.Info("[App] 托盘图标双击: action=open_main");
                try { _openMain?.Invoke(); } catch (Exception ex) { Logger.Warn($"[App] 托盘双击打开主界面失败: action=open_main reason={ex.Message} outcome=failed"); }
            };
            BuildContextMenu();
            App.LanguageChanged += OnLanguageChanged;
            App.ThemeChanged += OnThemeChanged;
            Logger.Info($"[App] 托盘通知服务已初始化: icon_loaded={_icon.Icon != null} outcome=ok");
        }

        public void Show(string title, string message, int timeoutMs = 8000)
        {
            try
            {
                _icon.BalloonTipTitle = title ?? "SrcBox";
                _icon.BalloonTipText = message ?? "";
                _icon.BalloonTipIcon = ToolTipIcon.Info;
                _icon.ShowBalloonTip(timeoutMs);
                Logger.Info($"[App] 托盘通知已显示: title={title} message={message} timeout_ms={timeoutMs} outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[App] 托盘通知显示失败: title={title} message={message} timeout_ms={timeoutMs} reason={ex.Message} outcome=failed");
            }
        }
        public void SetTrayTooltip(string text)
        {
            try
            {
                var value = string.IsNullOrWhiteSpace(text) ? "SrcBox" : text.Trim();
                const int maxLen = 63;
                if (value.Length > maxLen) value = value.Substring(0, maxLen);
                _icon.Text = value;
            }
            catch { }
        }
        bool IsDarkMode()
        {
            try
            {
                var mode = AppSettings.Current?.ThemeMode ?? "System";
                if (string.Equals(mode, "Dark", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase)) return false;
                // System default - check registry
                var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key != null)
                {
                    var v = key.GetValue("AppsUseLightTheme");
                    if (v is int i) return i == 0; // 0 = dark, 1 = light
                }
            }
            catch { }
            return false;
        }
        void BuildContextMenu()
        {
            _menu = new ContextMenuStrip();
            var dark = IsDarkMode();
            if (dark)
            {
                _menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColorTable());
                _menu.ForeColor = Color.White;
            }
            else
                _menu.Renderer = new ToolStripProfessionalRenderer();
            var miOpen = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Tray_OpenMain", "打开主界面"));
            if (dark) miOpen.ForeColor = Color.White;
            miOpen.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=open_main");
                try { _openMain?.Invoke(); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=open_main reason={ex.Message} outcome=failed"); }
            };

            var miReminder = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Tray_OpenReminder", "预约管理"));
            if (dark) miReminder.ForeColor = Color.White;
            miReminder.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=open_reminder");
                try { _openReminder?.Invoke(); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=open_reminder reason={ex.Message} outcome=failed"); }
            };

            var miRecordingList = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Tray_OpenRecordingList", "正在录制"));
            if (dark) miRecordingList.ForeColor = Color.White;
            miRecordingList.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=open_recording_list");
                try { _openRecordingList?.Invoke(); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=open_recording_list reason={ex.Message} outcome=failed"); }
            };

            // Multi-screen submenu
            var miMultiScreen = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Tray_MultiScreen", "多屏播放"));
            if (dark) miMultiScreen.ForeColor = Color.White;
            var mi4Screen = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Tray_4Screen", "4 屏"));
            if (dark) mi4Screen.ForeColor = Color.White;
            mi4Screen.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=open_multiscreen screens=4");
                try { _openMultiScreen?.Invoke(4); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=open_multiscreen screens=4 reason={ex.Message} outcome=failed"); }
            };
            var mi6Screen = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Tray_6Screen", "6 屏"));
            if (dark) mi6Screen.ForeColor = Color.White;
            mi6Screen.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=open_multiscreen screens=6");
                try { _openMultiScreen?.Invoke(6); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=open_multiscreen screens=6 reason={ex.Message} outcome=failed"); }
            };
            var mi9Screen = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Tray_9Screen", "9 屏"));
            if (dark) mi9Screen.ForeColor = Color.White;
            mi9Screen.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=open_multiscreen screens=9");
                try { _openMultiScreen?.Invoke(9); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=open_multiscreen screens=9 reason={ex.Message} outcome=failed"); }
            };
            miMultiScreen.DropDownItems.Add(mi4Screen);
            miMultiScreen.DropDownItems.Add(mi6Screen);
            miMultiScreen.DropDownItems.Add(mi9Screen);

            var miM3uManage = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Tray_ChannelData", "频道数据"));
            if (dark) miM3uManage.ForeColor = Color.White;
            miM3uManage.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=open_channel_data");
                try { _openM3uManage?.Invoke(); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=open_channel_data reason={ex.Message} outcome=failed"); }
            };
            var miSettings = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Menu_Settings", "设置"));
            if (dark) miSettings.ForeColor = Color.White;
            miSettings.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=open_settings");
                try { _openSettings?.Invoke(); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=open_settings reason={ex.Message} outcome=failed"); }
            };
            var miExit = new ToolStripMenuItem(LibmpvIptvClient.Helpers.Localizer.S("Menu_Exit", "退出"));
            if (dark) miExit.ForeColor = Color.White;
            miExit.Click += (s, e) =>
            {
                Logger.Info("[App] 托盘菜单点击: action=exit_app");
                try { _exitApp?.Invoke(); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单动作失败: action=exit_app reason={ex.Message} outcome=failed"); }
            };
            _menu.Items.Add(miOpen);
            _menu.Items.Add(miReminder);
            _menu.Items.Add(miRecordingList);
            _menu.Items.Add(miMultiScreen);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(miM3uManage);
            _menu.Items.Add(miSettings);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(miExit);
            _icon.ContextMenuStrip = _menu;
        }
        void OnLanguageChanged()
        {
            try { BuildContextMenu(); Logger.Info("[App] 托盘菜单已随界面语言重建: outcome=ok"); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单随语言重建失败: reason={ex.Message} outcome=failed"); }
        }
        void OnThemeChanged()
        {
            try { BuildContextMenu(); Logger.Info("[App] 托盘菜单已随主题重建: outcome=ok"); } catch (Exception ex) { Logger.Warn($"[App] 托盘菜单随主题重建失败: reason={ex.Message} outcome=failed"); }
        }
        public void SetMenuCallbacks(Action openMain, Action openSettings, Action exitApp,
                                     Action? openReminder = null, Action? openRecordingList = null,
                                     Action? openM3uManage = null, Action<int>? openMultiScreen = null)
        {
            _openMain = openMain;
            _openSettings = openSettings;
            _exitApp = exitApp;
            _openReminder = openReminder;
            _openRecordingList = openRecordingList;
            _openM3uManage = openM3uManage;
            _openMultiScreen = openMultiScreen;
            Logger.Debug($"[App] 托盘菜单回调已绑定: open_main={openMain != null} open_settings={openSettings != null} exit_app={exitApp != null} open_reminder={openReminder != null} open_recording_list={openRecordingList != null} open_m3u_manage={openM3uManage != null} open_multiscreen={openMultiScreen != null}");
        }
        public void ShowWithLogo(string channel, string program, DateTime startLocal, string? logoPath, int timeoutMs = 8000)
        {
            Icon? old = null;
            IntPtr hIconToDestroy = IntPtr.Zero;
            Logger.Info($"[App] 显示带台标的节目通知: channel={channel} program={program} start_local={startLocal:yyyy-MM-dd HH:mm} logo={logoPath} has_logo={!string.IsNullOrWhiteSpace(logoPath) && File.Exists(logoPath)} timeout_ms={timeoutMs}");
            try
            {
                old = _icon.Icon;
                if (!string.IsNullOrWhiteSpace(logoPath) && File.Exists(logoPath))
                {
                    using var bmp = new Bitmap(logoPath);
                    using var small = new Bitmap(bmp, new Size(32, 32));
                    var hIcon = small.GetHicon();
                    hIconToDestroy = hIcon;
                    _icon.Icon = Icon.FromHandle(hIcon);
                }
                else
                {
                    Logger.Debug($"[App] 台标文件不可用，通知使用当前托盘图标: channel={channel} logo={logoPath}");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[App] 创建通知台标图标失败，使用当前托盘图标: channel={channel} logo={logoPath} reason={ex.Message} outcome=fallback");
            }
            try
            {
                var title = string.IsNullOrWhiteSpace(channel) ? "SrcBox" : channel;
                var body = $"{program}  {startLocal:yyyy-MM-dd HH:mm}";
                Show(title, body, timeoutMs);
            }
            finally
            {
                try { if (old != null) _icon.Icon = old; } catch { }
                if (hIconToDestroy != IntPtr.Zero) DestroyIcon(hIconToDestroy);
            }
        }

        public void Dispose()
        {
            try { _icon.Visible = false; _icon.Dispose(); Logger.Info("[App] 托盘通知服务已释放: outcome=ok"); }
            catch (Exception ex) { Logger.Warn($"[App] 托盘通知服务释放失败: reason={ex.Message} outcome=failed"); }
        }
    }

    internal class DarkMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(20, 20, 20);
        public override Color ImageMarginGradientBegin => Color.FromArgb(20, 20, 20);
        public override Color ImageMarginGradientEnd => Color.FromArgb(20, 20, 20);
    }
}
