using System.Collections.Generic;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

public sealed record AddM3uDialogResult(string Name, string Url, string EpgUrl);
public sealed record EditM3uResult(bool IsDelete, string Name, string Url, string EpgUrl);

public sealed class MainWindowDialogActionsViewModel : ViewModelBase
{
    private const string PlaylistFilter = "Playlist Files (*.m3u;*.m3u8;*.txt)|*.m3u;*.m3u8;*.txt|All Files (*.*)|*.*";

    public string? PromptOpenFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = PlaylistFilter };
        var ok = dlg.ShowDialog() == true;
        LibmpvIptvClient.Diagnostics.Logger.Debug($"[App] 打开文件对话框 result={(ok ? "selected" : "cancelled")} file={dlg.FileName}");
        return ok ? dlg.FileName : null;
    }

    public IReadOnlyList<string> PromptOpenFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = PlaylistFilter,
            Multiselect = true
        };
        var ok = dlg.ShowDialog() == true;
        LibmpvIptvClient.Diagnostics.Logger.Debug($"[App] 添加 M3U 文件对话框 result={(ok ? "selected" : "cancelled")} count={(ok ? dlg.FileNames.Length : 0)} files={(ok ? string.Join(";", dlg.FileNames) : "")}");
        return ok ? dlg.FileNames : new List<string>();
    }

    public string? PromptOpenUrl(System.Windows.Window owner)
    {
        var dlg = new LibmpvIptvClient.AddM3uWindow
        {
            Owner = owner,
            Title = LibmpvIptvClient.Helpers.Localizer.S("Menu_OpenUrl", "打开链接")
        };
        dlg.HideNameField();
        if (dlg.ShowDialog() != true)
        {
            LibmpvIptvClient.Diagnostics.Logger.Debug("[App] 打开链接对话框已取消");
            return null;
        }

        var url = dlg.SourceUrl.Trim();
        LibmpvIptvClient.Diagnostics.Logger.Debug($"[App] 打开链接对话框结果 url={url}");
        return string.IsNullOrWhiteSpace(url) ? null : url;
    }

    public AddM3uDialogResult? PromptAddM3u(System.Windows.Window owner)
    {
        var dlg = new LibmpvIptvClient.AddM3uWindow { Owner = owner };
        if (dlg.ShowDialog() != true)
        {
            LibmpvIptvClient.Diagnostics.Logger.Debug("[Playlist] 添加 M3U 链接对话框已取消");
            return null;
        }

        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 添加 M3U 链接对话框结果 name={dlg.SourceName} url={dlg.SourceUrl} epgUrl={dlg.SourceEpgUrl}");
        return new AddM3uDialogResult(dlg.SourceName, dlg.SourceUrl, dlg.SourceEpgUrl);
    }

    public EditM3uResult? PromptEditM3u(System.Windows.Window owner, string currentName, string currentUrl, bool topmost, string? currentEpgUrl = null)
    {
        var dlg = new LibmpvIptvClient.EditM3uWindow(currentName, currentUrl, currentEpgUrl) { Owner = owner };
        try { dlg.Topmost = topmost; } catch { }
        
        if (dlg.ShowDialog() == true)
        {
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 编辑 M3U 源对话框结果 delete={dlg.IsDeleteRequested} name={dlg.SourceName} url={dlg.SourceUrl} epgUrl={dlg.SourceEpgUrl}");
            return new EditM3uResult(dlg.IsDeleteRequested, dlg.SourceName, dlg.SourceUrl, dlg.SourceEpgUrl);
        }
        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 编辑 M3U 源对话框已取消 name={currentName}");
        return null;
    }
}
