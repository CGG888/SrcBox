using LibmpvIptvClient.Architecture.Application.Shared;
using System.Windows;
using System.Windows.Input;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed record AppearancePreviewResult(
    string PreviewLanguage,
    string PreviewTheme,
    bool AppliedLanguage,
    bool AppliedTheme);

public sealed record TimeOverrideModeChangePrompt(
    bool ShouldConfirm,
    string Message,
    string Title);

public sealed class SettingsWindowUiActionsViewModel : ViewModelBase
{
    private readonly SettingsAppearanceViewModel _appearanceViewModel;
    private readonly SettingsTimeOverrideViewModel _timeOverrideViewModel;
    private readonly IThemeTitleBarService _themeTitleBarService;
    private readonly ILocalizationService _localizationService;

    public SettingsWindowUiActionsViewModel(
        SettingsAppearanceViewModel appearanceViewModel,
        SettingsTimeOverrideViewModel timeOverrideViewModel,
        IThemeTitleBarService themeTitleBarService,
        ILocalizationService localizationService)
    {
        _appearanceViewModel = appearanceViewModel;
        _timeOverrideViewModel = timeOverrideViewModel;
        _themeTitleBarService = themeTitleBarService;
        _localizationService = localizationService;
    }

    public AppearancePreviewResult ApplyAppearancePreview(
        bool appearanceInitialized,
        int languageIndex,
        int themeIndex,
        string previewLanguage,
        string previewTheme,
        Window window)
    {
        if (!appearanceInitialized)
        {
            Logger.Debug("[Settings] 外观预览已跳过: section=appearance reason=not_initialized outcome=noop");
            return new AppearancePreviewResult(previewLanguage, previewTheme, false, false);
        }

        var plan = _appearanceViewModel.BuildPreviewPlan(
            languageIndex,
            themeIndex,
            previewLanguage,
            previewTheme);

        if (plan.ApplyLanguage)
        {
            var oldLanguage = previewLanguage;
            App.ApplyLanguage(plan.Selection.LanguageTag);
            previewLanguage = plan.Selection.LanguageTag;
            Logger.Info($"[Settings] 界面语言预览已应用: section=appearance old={oldLanguage} new={plan.Selection.LanguageTag} outcome=ok");
        }

        if (plan.ApplyTheme)
        {
            var oldTheme = previewTheme;
            App.ApplyTheme(plan.Selection.ThemeMode);
            previewTheme = plan.Selection.ThemeMode;
            _themeTitleBarService.Apply(window, plan.Selection.ThemeMode);
            Logger.Info($"[Settings] 主题模式预览已应用: section=appearance old={oldTheme} new={plan.Selection.ThemeMode} outcome=ok");
        }

        if (!plan.ApplyLanguage && !plan.ApplyTheme)
        {
            Logger.Debug($"[Settings] 外观预览无变化: section=appearance language={previewLanguage} theme={previewTheme} outcome=noop");
        }

        return new AppearancePreviewResult(previewLanguage, previewTheme, plan.ApplyLanguage, plan.ApplyTheme);
    }

    public TimeOverrideModeChangePrompt BuildModeChangePrompt(int newIndex)
    {
        if (!_timeOverrideViewModel.NeedsConfirmationForModeChange(newIndex))
        {
            Logger.Debug($"[Settings] 时间覆盖模式变更无需确认: section=time_override new_mode_index={newIndex} outcome=no_confirm");
            return new TimeOverrideModeChangePrompt(false, string.Empty, string.Empty);
        }

        var msg = _localizationService.GetText(
            "UI_TimeOverride_ConfirmReplaceAll",
            "将完全替换时间参数，可能影响非时间参数的顺序或兼容性。确定继续？");
        var title = _localizationService.GetText("Common_Tips", "提示");
        Logger.Info($"[Settings] 时间覆盖模式变更需要确认: section=time_override new_mode_index={newIndex} prompt=replace_all outcome=confirm");
        return new TimeOverrideModeChangePrompt(true, msg, title);
    }

    public TimeOverrideVisibilityState BuildTimeOverrideVisibility(int layoutIndex)
    {
        var state = _timeOverrideViewModel.GetVisibilityState(layoutIndex);
        Logger.Debug($"[Settings] 时间覆盖布局字段已切换: section=time_override layout_index={layoutIndex} show_start={state.ShowStart} show_end={state.ShowEnd} show_duration={state.ShowDuration} show_playseek={state.ShowPlayseek}");
        return state;
    }

    public bool ShouldTriggerDebug(Key key)
    {
        var trigger = key == Key.F1;
        if (trigger)
            Logger.Debug($"[Settings] 调试窗口快捷键已触发: key={key}");
        return trigger;
    }
}
