using LibmpvIptvClient.Architecture.Application.Shared;
using LibmpvIptvClient.Services;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed record WebDavActionResult(
    string Title,
    string Message,
    bool ShouldReload,
    bool IsCancelled);

public sealed record WebDavRestoreConfirmation(
    bool ShouldConfirm,
    string Title,
    string Message);

public sealed class SettingsWebDavActionsViewModel(
    SettingsWebDavViewModel webDavViewModel,
    ILocalizationService localizationService) : ViewModelBase
{
    public async Task<WebDavActionResult> TestConnectionAsync(SettingsWebDavFormState form, CancellationToken cancellationToken = default)
    {
        var title = localizationService.GetText("Common_Tips", "提示");
        var cfg = webDavViewModel.BuildTestConfig(form);
        var validation = webDavViewModel.ValidateAndNormalizeBaseUrl(cfg.BaseUrl);
        if (!validation.IsValid)
        {
            Logger.Warn($"[Settings] WebDAV 连接测试前置校验失败: base_url={cfg.BaseUrl} reason={validation.ErrorMessage} outcome=invalid");
            return new WebDavActionResult(title, validation.ErrorMessage, false, false);
        }

        cfg.BaseUrl = validation.NormalizedBaseUrl;
        var cli = new WebDavClient(cfg);
        Logger.Info($"[Settings] WebDAV 连接测试开始: base_url={cfg.BaseUrl} username={cfg.Username} self_signed={cfg.AllowSelfSignedCert}");
        bool ok;
        try
        {
            ok = await cli.TestConnectionAsync(cfg.BaseUrl).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Error($"[Settings] WebDAV 连接测试异常: base_url={cfg.BaseUrl} reason={ex.Message} outcome=failed");
            throw;
        }
        var msg = ok
            ? localizationService.GetText("Msg_WebDAV_Connected", "连接成功")
            : localizationService.GetText("Msg_WebDAV_ConnectionFailed", "连接失败");
        if (ok)
            Logger.Info($"[Settings] WebDAV 连接测试成功: base_url={cfg.BaseUrl} outcome=connected");
        else
            Logger.Warn($"[Settings] WebDAV 连接测试失败: base_url={cfg.BaseUrl} outcome=failed");
        return new WebDavActionResult(title, msg, false, false);
    }

    public async Task<WebDavActionResult> BackupUserDataAsync(SettingsWebDavFormState form, string baseDir, CancellationToken cancellationToken = default)
    {
        var title = localizationService.GetText("Common_Tips", "提示");
        var cfg = webDavViewModel.BuildUserDataTransferConfig(form);
        Logger.Info($"[Settings] WebDAV 用户数据备份请求: base_url={cfg.BaseUrl} base_dir={baseDir}");
        var result = await webDavViewModel.BackupUserDataAsync(cfg, baseDir, cancellationToken).ConfigureAwait(false);
        return new WebDavActionResult(title, result.Message, false, false);
    }

    public WebDavRestoreConfirmation BuildRestoreConfirmation(string baseDir)
    {
        var title = localizationService.GetText("Common_Tips", "提示");
        var message = localizationService.GetText("UI_WebDAV_Restore_Confirm", "将覆盖本地用户数据，确定继续？");
        var hasLocalData = webDavViewModel.HasLocalUserData(baseDir);
        Logger.Debug($"[Settings] WebDAV 恢复确认状态: base_dir={baseDir} should_confirm={hasLocalData}");
        return new WebDavRestoreConfirmation(hasLocalData, title, message);
    }

    public async Task<WebDavActionResult> RestoreUserDataAsync(SettingsWebDavFormState form, string baseDir, CancellationToken cancellationToken = default)
    {
        var title = localizationService.GetText("Common_Tips", "提示");
        var cfg = webDavViewModel.BuildUserDataTransferConfig(form);
        Logger.Info($"[Settings] WebDAV 用户数据恢复请求: base_url={cfg.BaseUrl} base_dir={baseDir}");
        var result = await webDavViewModel.RestoreUserDataAsync(cfg, baseDir, cancellationToken).ConfigureAwait(false);
        Logger.Debug($"[Settings] WebDAV 用户数据恢复后处理: base_url={cfg.BaseUrl} success_count={result.SuccessCount} should_reload={result.SuccessCount > 0} outcome={(result.SuccessCount > 0 ? "reload" : "none")}");
        return new WebDavActionResult(title, result.Message, result.SuccessCount > 0, false);
    }

    public async Task<WebDavActionResult> TestRecordingsWriteAsync(SettingsWebDavFormState form, CancellationToken cancellationToken = default)
    {
        var title = localizationService.GetText("Common_Tips", "提示");
        var cfg = webDavViewModel.BuildRecordingsTransferConfig(form);
        Logger.Info($"[Settings] WebDAV 录制目录写入测试请求: base_url={cfg.BaseUrl} recordings_path={cfg.RecordingsPath}");
        var result = await webDavViewModel.TestRecordingsWriteAsync(cfg, cancellationToken).ConfigureAwait(false);
        return new WebDavActionResult(title, result.Message, false, false);
    }
}
