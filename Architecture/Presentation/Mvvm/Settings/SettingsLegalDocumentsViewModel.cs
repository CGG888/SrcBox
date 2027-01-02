using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Shared;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed record SettingsLegalDocumentOpenResult(
    bool IsSuccess,
    string Title,
    string Content,
    string ErrorMessage);

public sealed class SettingsLegalDocumentsViewModel(
    ISettingsLegalDocumentService legalService,
    ILocalizationService localizationService) : ViewModelBase
{
    public async Task<SettingsLegalDocumentOpenResult> LoadLicenseAsync(CancellationToken cancellationToken = default)
    {
        var title = localizationService.GetText("UI_License", "开源许可证");
        var error = localizationService.GetText("Msg_FetchLicenseFailed", "无法获取许可证内容。");
        Logger.Debug("[Settings] 开始加载法律文档: document=license");
        var content = await legalService.LoadLicenseContentAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(content))
        {
            Logger.Warn($"[Settings] 法律文档内容为空: document=license title={title} reason=empty_content outcome=failed");
            return new SettingsLegalDocumentOpenResult(false, title, string.Empty, error);
        }

        Logger.Info($"[Settings] 法律文档已加载: document=license title={title} chars={content.Length} outcome=ok");
        return new SettingsLegalDocumentOpenResult(true, title, content, string.Empty);
    }

    public async Task<SettingsLegalDocumentOpenResult> LoadThirdPartyAsync(CancellationToken cancellationToken = default)
    {
        var title = localizationService.GetText("UI_ThirdParty", "第三方声明");
        var error = localizationService.GetText("Msg_FetchThirdPartyFailed", "无法获取第三方声明内容。");
        Logger.Debug("[Settings] 开始加载法律文档: document=third_party");
        var content = await legalService.LoadThirdPartyContentAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(content))
        {
            Logger.Warn($"[Settings] 法律文档内容为空: document=third_party title={title} reason=empty_content outcome=failed");
            return new SettingsLegalDocumentOpenResult(false, title, string.Empty, error);
        }

        Logger.Info($"[Settings] 法律文档已加载: document=third_party title={title} chars={content.Length} outcome=ok");
        return new SettingsLegalDocumentOpenResult(true, title, content, string.Empty);
    }
}
