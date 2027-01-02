using System.Diagnostics;
using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed class SettingsShellActionsViewModel : ViewModelBase
{
    public string DocsUrl => "https://srcbox.top/guide/catchup-timeshift.html";
    public string IssuesUrl => "https://github.com/CGG888/SrcBox/issues";

    public void OpenDocs()
    {
        OpenUrlInternal(DocsUrl);
    }

    public void OpenIssues()
    {
        OpenUrlInternal(IssuesUrl);
    }

    public void OpenUrl(string url)
    {
        OpenUrlInternal(url);
    }

    public void RaiseDebug(Action? debugRequested)
    {
        try
        {
            debugRequested?.Invoke();
            Logger.Debug($"[Settings] 已请求打开调试窗口: has_handler={debugRequested != null} outcome=ok");
        }
        catch (Exception ex)
        {
            Logger.Warn($"[Settings] 打开调试窗口失败: reason={ex.Message} outcome=failed");
        }
    }

    private static void OpenUrlInternal(string url)
    {
        Logger.Info($"[Settings] 打开外部链接: url={url}");
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Error($"[Settings] 打开外部链接失败: url={url} reason={ex.Message} outcome=failed");
            throw;
        }
    }
}
