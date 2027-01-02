using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed record TimePreviewResult(string PreviewUrl, string PreviewTemplate);

public sealed class SettingsTimePreviewActionsViewModel : ViewModelBase
{
    private readonly SettingsTimeOverrideViewModel _timeOverrideViewModel;

    public SettingsTimePreviewActionsViewModel(SettingsTimeOverrideViewModel timeOverrideViewModel)
    {
        _timeOverrideViewModel = timeOverrideViewModel;
    }

    public TimePreviewResult BuildPreview(string baseUrl, SettingsTimeOverrideFormState form, bool isTimeshift)
    {
        var kind = isTimeshift ? "timeshift" : "replay";
        if (string.IsNullOrWhiteSpace(baseUrl))
            Logger.Warn($"[Settings] 时间覆盖预览的示例地址为空: kind={kind} outcome=preview_without_base");
        var url = _timeOverrideViewModel.GeneratePreviewResult(baseUrl, form, isTimeshift);
        var tpl = _timeOverrideViewModel.GenerateTemplatePreview(baseUrl, form);
        Logger.Info($"[Settings] 时间覆盖预览已生成: kind={kind} base_url={baseUrl} preview_url={url} template={tpl} outcome=ok");
        return new TimePreviewResult(url, tpl);
    }
}
