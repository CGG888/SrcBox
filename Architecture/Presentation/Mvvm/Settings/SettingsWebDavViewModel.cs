using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Shared;
using System.IO;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed record SettingsWebDavFormState(
    bool Enabled,
    string BaseUrl,
    string Username,
    string Token,
    bool AllowSelfSignedCert,
    string RootPath,
    string RecordingsPath,
    string UserDataPath);

public sealed record SettingsWebDavValidationResult(
    bool IsValid,
    string NormalizedBaseUrl,
    string ErrorMessage);

public sealed class SettingsWebDavViewModel(
    ILocalizationService localizationService,
    IWebDavSettingsService webDavService) : ViewModelBase
{
    public SettingsWebDavFormState BuildFormState(WebDavConfig? config)
    {
        if (config is null)
        {
            Logger.Debug("[Settings] WebDAV 表单已加载: section=webdav source=null (defaults)");
            return new SettingsWebDavFormState(
                false,
                string.Empty,
                string.Empty,
                string.Empty,
                false,
                "/srcbox/",
                "/srcbox/recordings/",
                "/srcbox/user-data/");
        }

        var token = LibmpvIptvClient.Services.CryptoUtil.UnprotectString(config.EncryptedToken ?? string.Empty);
        var state = new SettingsWebDavFormState(
            config.Enabled,
            config.BaseUrl ?? string.Empty,
            config.Username ?? string.Empty,
            token,
            config.AllowSelfSignedCert,
            config.RootPath ?? "/srcbox/",
            config.RecordingsPath ?? "/srcbox/recordings/",
            config.UserDataPath ?? "/srcbox/user-data/");
        Logger.Debug($"[Settings] WebDAV 表单已加载: section=webdav enabled={state.Enabled} base_url={state.BaseUrl} username={state.Username} has_credential={!string.IsNullOrEmpty(state.Token)} self_signed={state.AllowSelfSignedCert} root={state.RootPath} recordings_path={state.RecordingsPath} user_data_path={state.UserDataPath}");
        return state;
    }

    public WebDavConfig BuildSaveConfig(SettingsWebDavFormState form)
    {
        var token = (form.Token ?? string.Empty).Trim();
        var config = new WebDavConfig
        {
            Enabled = form.Enabled,
            BaseUrl = (form.BaseUrl ?? string.Empty).Trim(),
            Username = (form.Username ?? string.Empty).Trim(),
            TokenOrPassword = token,
            EncryptedToken = LibmpvIptvClient.Services.CryptoUtil.ProtectString(token),
            AllowSelfSignedCert = form.AllowSelfSignedCert,
            RootPath = NormalizePath(form.RootPath, "/srcbox/"),
            RecordingsPath = NormalizePath(form.RecordingsPath, "/srcbox/recordings/"),
            UserDataPath = NormalizePath(form.UserDataPath, "/srcbox/user-data/")
        };
        Logger.Info($"[Settings] WebDAV 设置已写入: section=webdav enabled={config.Enabled} base_url={config.BaseUrl} username={config.Username} has_credential={token.Length > 0} self_signed={config.AllowSelfSignedCert} root={config.RootPath} recordings_path={config.RecordingsPath} user_data_path={config.UserDataPath} outcome=ok");
        return config;
    }

    public WebDavConfig BuildTestConfig(SettingsWebDavFormState form)
    {
        Logger.Debug($"[Settings] WebDAV 测试配置已构建: section=webdav base_url={(form.BaseUrl ?? string.Empty).Trim()} username={(form.Username ?? string.Empty).Trim()} has_credential={!string.IsNullOrWhiteSpace(form.Token)} self_signed={form.AllowSelfSignedCert}");
        return new WebDavConfig
        {
            BaseUrl = (form.BaseUrl ?? string.Empty).Trim(),
            Username = (form.Username ?? string.Empty).Trim(),
            TokenOrPassword = (form.Token ?? string.Empty).Trim(),
            AllowSelfSignedCert = form.AllowSelfSignedCert
        };
    }

    public WebDavConfig BuildUserDataTransferConfig(SettingsWebDavFormState form)
    {
        var cfg = BuildTestConfig(form);
        cfg.UserDataPath = NormalizePath(form.UserDataPath, "/srcbox/user-data/");
        Logger.Debug($"[Settings] WebDAV 用户数据迁移配置已构建: section=webdav user_data_path={cfg.UserDataPath}");
        return cfg;
    }

    public WebDavConfig BuildRecordingsTransferConfig(SettingsWebDavFormState form)
    {
        var cfg = BuildTestConfig(form);
        cfg.RecordingsPath = NormalizePath(form.RecordingsPath, "/srcbox/recordings/");
        Logger.Debug($"[Settings] WebDAV 录制目录测试配置已构建: section=webdav recordings_path={cfg.RecordingsPath}");
        return cfg;
    }

    public SettingsWebDavValidationResult ValidateAndNormalizeBaseUrl(string? baseUrl)
    {
        var (isValid, normalized, error) = webDavService.ValidateAndNormalizeBaseUrl(baseUrl);
        if (isValid)
            Logger.Debug($"[Settings] WebDAV 地址校验通过: section=webdav input={baseUrl} normalized={normalized}");
        else
            Logger.Warn($"[Settings] WebDAV 地址校验失败: section=webdav input={baseUrl} reason={error} outcome=invalid");
        return new SettingsWebDavValidationResult(isValid, normalized, error);
    }

    public bool HasLocalUserData(string baseDir)
    {
        var hasData = webDavService.HasLocalUserData(baseDir);
        Logger.Debug($"[Settings] WebDAV 本地用户数据检查: section=webdav base_dir={baseDir} has_local_data={hasData}");
        return hasData;
    }

    public async Task<WebDavTransferResult> BackupUserDataAsync(WebDavConfig cfg, string baseDir, CancellationToken cancellationToken = default)
    {
        Logger.Info($"[Settings] WebDAV 用户数据备份开始: section=webdav base_url={cfg.BaseUrl} base_dir={baseDir}");
        var result = await webDavService.BackupUserDataAsync(cfg, baseDir, cancellationToken).ConfigureAwait(false);
        LogTransferResult("backup_user_data", cfg, result);
        return result;
    }

    public async Task<WebDavTransferResult> RestoreUserDataAsync(WebDavConfig cfg, string baseDir, CancellationToken cancellationToken = default)
    {
        Logger.Info($"[Settings] WebDAV 用户数据恢复开始: section=webdav base_url={cfg.BaseUrl} base_dir={baseDir}");
        var result = await webDavService.RestoreUserDataAsync(cfg, baseDir, cancellationToken).ConfigureAwait(false);
        LogTransferResult("restore_user_data", cfg, result);
        return result;
    }

    public async Task<WebDavTransferResult> TestRecordingsWriteAsync(WebDavConfig cfg, CancellationToken cancellationToken = default)
    {
        Logger.Info($"[Settings] WebDAV 录制目录写入测试开始: section=webdav base_url={cfg.BaseUrl} recordings_path={cfg.RecordingsPath}");
        var result = await webDavService.TestRecordingsWriteAsync(cfg, cancellationToken).ConfigureAwait(false);
        LogTransferResult("test_recordings_write", cfg, result);
        return result;
    }

    private static void LogTransferResult(string action, WebDavConfig cfg, WebDavTransferResult result)
    {
        if (result.SuccessCount > 0)
            Logger.Info($"[Settings] WebDAV {action} 完成: section=webdav base_url={cfg.BaseUrl} success_count={result.SuccessCount} message={result.Message} outcome=ok");
        else if (string.Equals(action, "test_recordings_write", StringComparison.Ordinal))
            Logger.Warn($"[Settings] WebDAV {action} 未通过: section=webdav base_url={cfg.BaseUrl} success_count={result.SuccessCount} message={result.Message} outcome=failed");
        else
            Logger.Error($"[Settings] WebDAV {action} 失败: section=webdav base_url={cfg.BaseUrl} success_count={result.SuccessCount} message={result.Message} outcome=failed");
    }

    private static string NormalizePath(string? path, string fallback)
    {
        var value = (path ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
