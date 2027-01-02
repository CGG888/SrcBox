using LibmpvIptvClient.Architecture.Application.Shared;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed record LegalDocumentActionState(
    object? ButtonContent,
    bool IsButtonEnabled,
    bool ShouldShowDialog,
    string DialogTitle,
    string DialogContent,
    string ErrorMessage,
    string TipsTitle);

public sealed class SettingsLegalActionsViewModel(
    SettingsLegalDocumentsViewModel legalDocumentsViewModel,
    ILocalizationService localizationService) : ViewModelBase
{
    public LegalDocumentActionState CreateLoadingState(object? buttonContent)
    {
        return new LegalDocumentActionState(
            buttonContent,
            false,
            false,
            string.Empty,
            string.Empty,
            string.Empty,
            localizationService.GetText("Common_Tips", "提示"));
    }

    public LegalDocumentActionState CreateErrorState(string errorMessage)
    {
        return new LegalDocumentActionState(
            null,
            true,
            false,
            string.Empty,
            string.Empty,
            errorMessage,
            localizationService.GetText("Common_Tips", "提示"));
    }

    public LegalDocumentActionState CreateDialogState(string title, string content)
    {
        return new LegalDocumentActionState(
            null,
            true,
            true,
            title,
            content,
            string.Empty,
            localizationService.GetText("Common_Tips", "提示"));
    }

    public async Task<LegalDocumentActionState> LoadLicenseAsync(CancellationToken cancellationToken = default)
    {
        Logger.Debug("[Settings] 开始打开法律文档: document=license");
        var result = await legalDocumentsViewModel.LoadLicenseAsync(cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Logger.Warn($"[Settings] 打开法律文档失败: document=license reason={result.ErrorMessage} outcome=failed");
            return CreateErrorState(result.ErrorMessage);
        }

        Logger.Info($"[Settings] 开源许可证对话框已准备: document=license title={result.Title} chars={result.Content.Length} outcome=ok");
        return CreateDialogState(result.Title, result.Content);
    }

    public async Task<LegalDocumentActionState> LoadThirdPartyAsync(CancellationToken cancellationToken = default)
    {
        Logger.Debug("[Settings] 开始打开法律文档: document=third_party");
        var result = await legalDocumentsViewModel.LoadThirdPartyAsync(cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            Logger.Warn($"[Settings] 打开法律文档失败: document=third_party reason={result.ErrorMessage} outcome=failed");
            return CreateErrorState(result.ErrorMessage);
        }

        Logger.Info($"[Settings] 第三方声明对话框已准备: document=third_party title={result.Title} chars={result.Content.Length} outcome=ok");
        return CreateDialogState(result.Title, result.Content);
    }
}
