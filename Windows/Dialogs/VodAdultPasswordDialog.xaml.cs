using System.Windows;

namespace LibmpvIptvClient
{
    public partial class VodAdultPasswordDialog : Window
    {
        public enum PasswordAction { Enable, Disable, Change }

        readonly PasswordAction _action;
        readonly Func<string, string, string, string?> _validate;

        public string CurrentPassword => CurrentBox.Password;
        public string NewPassword => NewBox.Password;

        public VodAdultPasswordDialog(PasswordAction action, Func<string, string, string, string?> validate)
        {
            _action = action;
            _validate = validate;
            InitializeComponent();
            Loaded += (_, _) => { try { Helpers.ThemeHelper.ApplyTitleBarByTheme(this); } catch { } CurrentBox.Focus(); };
            Title = Text("Vod_Settings_AdultTitle", "成人内容保护");
            HeadingText.Text = _action switch
            {
                PasswordAction.Enable => Text("Vod_Settings_AdultEnableTitle", "设置成人内容保护密码"),
                PasswordAction.Disable => Text("Vod_Settings_AdultDisableTitle", "验证密码以关闭成人内容过滤"),
                _ => Text("Vod_Settings_AdultChangeTitle", "修改成人内容保护密码")
            };
            DescriptionText.Text = _action switch
            {
                PasswordAction.Enable => Text("Vod_Settings_AdultEnableHint", "启用后，疑似成人的影片、搜索与推荐将被隐藏，桌面、手机遥控器和历史收藏同步生效。密码至少 8 个字符，请妥善保管。"),
                PasswordAction.Disable => Text("Vod_Settings_AdultDisableHint", "请输入启用保护时设置的密码。验证通过后，本次设置保存时才会关闭过滤。"),
                _ => Text("Vod_Settings_AdultChangeHint", "请先验证当前密码，再设置新密码；至少 8 个字符。")
            };
            CurrentLabel.Text = Text("Vod_Settings_AdultCurrentPassword", "当前密码");
            CurrentLabel.Visibility = _action == PasswordAction.Enable ? Visibility.Collapsed : Visibility.Visible;
            CurrentBox.Visibility = CurrentLabel.Visibility;
            NewLabel.Text = Text("Vod_Settings_AdultNewPassword", "新密码");
            ConfirmLabel.Text = Text("Vod_Settings_AdultConfirmPassword", "确认新密码");
            var newVisibility = _action == PasswordAction.Disable ? Visibility.Collapsed : Visibility.Visible;
            NewLabel.Visibility = newVisibility;
            NewBox.Visibility = newVisibility;
            ConfirmLabel.Visibility = newVisibility;
            ConfirmBox.Visibility = newVisibility;
            ConfirmButton.Content = Text("Vod_Settings_AdultConfirm", "确认");
            CancelButton.Content = Text("Vod_Settings_AdultCancel", "取消");
            NewBox.PasswordChanged += (_, _) => ErrorText.Visibility = Visibility.Collapsed;
            ConfirmBox.PasswordChanged += (_, _) => ErrorText.Visibility = Visibility.Collapsed;
            CurrentBox.PasswordChanged += (_, _) => ErrorText.Visibility = Visibility.Collapsed;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 打开成人保护密码对话框 action={_action}");
        }

        static string Text(string key, string fallback)
        {
            try { return System.Windows.Application.Current?.TryFindResource(key) as string ?? fallback; } catch { return fallback; }
        }

        void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            string? error;
            if (_action == PasswordAction.Disable && string.IsNullOrEmpty(CurrentBox.Password))
                error = Text("Vod_Settings_AdultPasswordRequired", "请输入当前密码");
            else if (_action == PasswordAction.Enable && string.IsNullOrEmpty(NewBox.Password))
                error = Text("Vod_Settings_AdultPasswordRequired", "请输入新密码");
            else if (_action == PasswordAction.Change && string.IsNullOrEmpty(CurrentBox.Password))
                error = Text("Vod_Settings_AdultPasswordRequired", "请输入当前密码");
            else
                error = _validate(CurrentBox.Password, NewBox.Password, ConfirmBox.Password);
            if (error != null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 成人保护密码校验失败 action={_action} error={error}");
                ErrorText.Text = error;
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 成人保护密码校验通过 action={_action}");
            DialogResult = true;
        }
    }
}
