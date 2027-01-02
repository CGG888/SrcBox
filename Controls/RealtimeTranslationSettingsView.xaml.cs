using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Translation;
using LibmpvIptvClient.Services.WebRemote.Voice;
using UserControl = System.Windows.Controls.UserControl;

namespace LibmpvIptvClient.Controls
{
    /// <summary>
    /// Settings tab for real-time speech translation subtitles: basic options, local ASR model,
    /// subtitle style editor with live preview, and translation provider management.
    /// </summary>
    public partial class RealtimeTranslationSettingsView : UserControl
    {
        private readonly SettingsRealtimeTranslationViewModel _viewModel = new();
        private bool _syncingSecrets;

        public RealtimeTranslationSettingsView()
        {
            InitializeComponent();
            DataContext = _viewModel;
            Diagnostics.Logger.Debug("[RealtimeSubtitle] 实时字幕设置视图已创建");
            _viewModel.StyleChanged += (_, _) => UpdatePreview();
            _viewModel.SelectedProviderChanged += (_, _) =>
            {
                UpdateProviderPanel();
                SyncSecretBoxes();
            };
            Loaded += (_, _) =>
            {
                SyncSecretBoxes();
                UpdatePreview();
                UpdateProviderPanel();
                UpdateAsrStatus();
            };
        }

        public SettingsRealtimeTranslationViewModel ViewModel => _viewModel;

        public void LoadSettings(RealtimeTranslationConfig? settings)
        {
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] 实时字幕设置视图加载配置 enabled={settings?.Enabled ?? false} source={settings?.SourceLanguage ?? ""} target={settings?.TargetLanguage ?? ""} providers={settings?.Providers.Count ?? 0}");
            _viewModel.LoadFrom(settings);
            SyncSecretBoxes();
            UpdatePreview();
            UpdateProviderPanel();
            UpdateAsrStatus();
        }

        public RealtimeTranslationConfig BuildSaveConfig() => _viewModel.BuildSaveConfig();

        /// <summary>Returns a validation error for the current draft, or null when it can be saved.</summary>
        public string? ValidateSettings() => _viewModel.Validate();

        public void RefreshModelStatus() => UpdateAsrStatus();

        private void UpdatePreview()
        {
            var style = _viewModel.BuildStyle();
            var bilingual = _viewModel.SubtitleModeIndex == 1;
            var badge = _viewModel.PreviewFallback
                ? Localizer.S("RealtimeTranslation_FallbackBadge", "原文")
                : "";
            PreviewSubtitle.Apply(
                style,
                _viewModel.PreviewTranslatedText,
                _viewModel.PreviewOriginalText,
                bilingual,
                _viewModel.PreviewFallback,
                badge);
        }

        private void UpdateProviderPanel()
        {
            ProviderEditPanel.Visibility = _viewModel.SelectedProvider != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateAsrStatus()
        {
            try
            {
                var installed = VoiceModelStore.IsInstalled(null);
                TxtAsrModelStatus.Text = installed
                    ? string.Format(
                        Localizer.S("RealtimeTranslation_ModelInstalled", "Installed ({0} MB)"), VoiceModelStore.TotalMegabytes)
                    : string.Format(
                        Localizer.S("RealtimeTranslation_ModelMissing", "Not installed (about {0} MB)"), VoiceModelStore.TotalMegabytes);
                BtnModelDownload.Content = installed
                    ? Localizer.S("RealtimeTranslation_ModelInstalledButton", "Model installed ✓")
                    : Localizer.S("RealtimeTranslation_DownloadModel", "Download model");
                TxtAsrInstallHint.Text = installed
                    ? Localizer.S(
                        "RealtimeTranslation_AsrInstalledHint",
                        "The model is ready. Return to the player and turn on the subtitle button on the progress bar to start; when it is off, local recognition and translation API stay stopped.")
                    : string.Format(
                        Localizer.S(
                            "RealtimeTranslation_AsrInstallSteps",
                            "1. Click “Download model” and wait for the download and automatic checksum verification (about {0} MB, resumable). 2. Return to the player and turn on the subtitle button on the progress bar. When that button is off, local recognition and translation API stay stopped."),
                        VoiceModelStore.TotalMegabytes);
            }
            catch (Exception ex)
            {
                TxtAsrModelStatus.Text = ex.Message;
                Diagnostics.Logger.Warn($"[RealtimeSubtitle] 语音模型状态刷新失败 error={ex.GetType().Name}: {ex.Message}");
            }
        }

        private void SyncSecretBoxes()
        {
            _syncingSecrets = true;
            try
            {
                var row = _viewModel.SelectedProvider;
                PbApiKey.Password = row?.ApiKey ?? "";
                PbSecondarySecret.Password = row?.SecondarySecret ?? "";
            }
            finally
            {
                _syncingSecrets = false;
            }
        }

        private void PbApiKey_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_syncingSecrets) return;
            if (_viewModel.SelectedProvider is { } row) row.ApiKey = PbApiKey.Password;
        }

        private void PbSecondarySecret_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_syncingSecrets) return;
            if (_viewModel.SelectedProvider is { } row) row.SecondarySecret = PbSecondarySecret.Password;
        }

        private void BtnAddPreset_Click(object sender, RoutedEventArgs e)
        {
            Diagnostics.Logger.Debug("[Translation] 打开翻译提供方预设菜单");
            var menu = new ContextMenu();
            AddPresetGroup(menu, "free", Localizer.S("RealtimeTranslation_GroupFree", "Free / Trial"));
            AddPresetGroup(menu, "local", Localizer.S("RealtimeTranslation_GroupLocal", "Local"));
            AddPresetGroup(menu, "domestic", Localizer.S("RealtimeTranslation_GroupDomestic", "Domestic Paid"));
            AddPresetGroup(menu, "global", Localizer.S("RealtimeTranslation_GroupGlobal", "Global Paid"));
            AddPresetGroup(menu, "reserved", Localizer.S("RealtimeTranslation_GroupReserved", "Dedicated Protocols (Reserved)"));
            menu.PlacementTarget = sender as UIElement;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void AddPresetGroup(ContextMenu menu, string group, string header)
        {
            var presets = TranslationProviderPresets.ByGroup(group).ToList();
            if (presets.Count == 0) return;
            var groupItem = new MenuItem { Header = header };
            foreach (var preset in presets)
            {
                var item = new MenuItem { Header = preset.DisplayName };
                var presetId = preset.PresetId;
                item.Click += (_, _) => _viewModel.AddPreset(presetId);
                groupItem.Items.Add(item);
            }
            menu.Items.Add(groupItem);
        }

        private void BtnAddCustom_Click(object sender, RoutedEventArgs e) =>
            _viewModel.AddPreset(TranslationProviderPresets.CustomOpenAiPresetId);

        private void BtnMoveUp_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(-1);

        private void BtnMoveDown_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(1);

        private void BtnRemoveProvider_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel.SelectedProvider == null) return;
            _viewModel.RemoveSelected();
            SyncSecretBoxes();
        }

        private async void BtnTestProvider_Click(object sender, RoutedEventArgs e)
        {
            try { await _viewModel.TestSelectedAsync(); }
            catch (Exception ex) { Diagnostics.Logger.Warn($"[Translation] 翻译提供方测试按钮异常 error={ex.GetType().Name}: {ex.Message}"); }
        }

        private async void BtnDiscoverModels_Click(object sender, RoutedEventArgs e)
        {
            try { await _viewModel.DiscoverModelsAsync(); }
            catch (Exception ex) { Diagnostics.Logger.Warn($"[Translation] 翻译模型发现按钮异常 error={ex.GetType().Name}: {ex.Message}"); }
        }

        private void BtnResetUsage_Click(object sender, RoutedEventArgs e) => _viewModel.ResetSelectedUsage();

        private void BtnResetStyle_Click(object sender, RoutedEventArgs e) => _viewModel.ResetStyleToDefaults();

        private void BtnModelDownload_Click(object sender, RoutedEventArgs e)
        {
            if (VoiceModelStore.IsInstalled(null))
            {
                Diagnostics.Logger.Info($"[Voice] 语音模型已安装，跳过下载 directory={VoiceModelStore.Resolve(null)}");
                try
                {
                    ModernMessageBox.Show(Window.GetWindow(this),
                        Localizer.S("RealtimeTranslation_ModelAlreadyInstalled", "The offline speech model is already installed."),
                        Localizer.S("Common_Tips", "Tips"),
                        MessageBoxButton.OK);
                }
                catch { }
                return;
            }

            try
            {
                Diagnostics.Logger.Info($"[Voice] 用户打开语音模型下载窗口 directory={VoiceModelStore.Resolve(null)} totalMegabytes={VoiceModelStore.TotalMegabytes}");
                var dialog = new VoiceModelDownloadWindow { Owner = Window.GetWindow(this) };
                dialog.ShowDialog();
                UpdateAsrStatus();
                if (dialog.Failure != null)
                {
                    Diagnostics.Logger.Warn($"[Voice] 语音模型下载窗口返回失败 error={dialog.Failure}");
                    ModernMessageBox.Show(Window.GetWindow(this), dialog.Failure,
                        Localizer.S("Common_Tips", "Tips"), MessageBoxButton.OK);
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Voice] 语音模型下载窗口异常 error={ex.GetType().Name}: {ex.Message}");
                try
                {
                    ModernMessageBox.Show(Window.GetWindow(this), ex.Message,
                        Localizer.S("Common_Tips", "Tips"), MessageBoxButton.OK);
                }
                catch { }
            }
        }
    }
}
