using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed class SettingsRecordingDrawerViewModel : ViewModelBase
{
    public RecordingConfig BuildTempConfig(RecordingConfig? source)
    {
        if (source == null)
        {
            Logger.Debug("[Settings] 录制临时配置已创建: section=recording source=null (defaults)");
            return new RecordingConfig();
        }

        var config = new RecordingConfig
        {
            Enabled = source.Enabled,
            DefaultPlayChoice = source.DefaultPlayChoice,
            LastPlayChoice = source.LastPlayChoice,
            SaveMode = source.SaveMode,
            DirTemplate = source.DirTemplate,
            FileTemplate = source.FileTemplate,
            VerifyDirReady = source.VerifyDirReady,
            GrowthTimeoutSec = source.GrowthTimeoutSec,
            RetryCount = source.RetryCount,
            UploadMaxConcurrency = source.UploadMaxConcurrency,
            UploadRetry = source.UploadRetry,
            UploadRetryBackoffMs = source.UploadRetryBackoffMs,
            UploadMaxKBps = source.UploadMaxKBps,
            ResumeUpload = source.ResumeUpload,
            RealtimeUploadIntervalSec = source.RealtimeUploadIntervalSec,
            RemoteTempSuffix = source.RemoteTempSuffix,
            RealtimeFinalizeEnabled = source.RealtimeFinalizeEnabled,
            RealtimeFinalizeDelaySec = source.RealtimeFinalizeDelaySec,
            RealtimeFinalizeMaxKBps = source.RealtimeFinalizeMaxKBps
        };
        Logger.Debug($"[Settings] 录制临时配置已创建: section=recording enabled={config.Enabled} save_mode={config.SaveMode} dir_template={config.DirTemplate} file_template={config.FileTemplate} retry={config.RetryCount} upload_retry={config.UploadRetry} outcome=ok");
        return config;
    }

    public void LoadDrawer(RecordingDrawer? drawer, RecordingConfig config)
    {
        drawer?.Load(config);
        Logger.Debug($"[Settings] 录制设置分区已加载: section=recording drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} save_mode={config.SaveMode} dir_template={config.DirTemplate}");
    }

    public void SaveDrawer(RecordingDrawer? drawer, RecordingConfig config)
    {
        drawer?.Save(config);
        Logger.Info($"[Settings] 录制设置已从界面回收: section=recording drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} default_play_choice={config.DefaultPlayChoice} save_mode={config.SaveMode} dir_template={config.DirTemplate} file_template={config.FileTemplate} verify_dir={config.VerifyDirReady} growth_timeout={config.GrowthTimeoutSec} retry={config.RetryCount} upload_concurrency={config.UploadMaxConcurrency} upload_retry={config.UploadRetry} upload_max_kbps={config.UploadMaxKBps} resume_upload={config.ResumeUpload} realtime_finalize={config.RealtimeFinalizeEnabled} outcome=ok");
    }
}
