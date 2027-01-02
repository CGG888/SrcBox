using System.Windows;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

public sealed record TitleBarPinState(bool Topmost, bool? IsChecked);

public sealed class MainWindowTitleBarActionsViewModel : ViewModelBase
{
    public TitleBarPinState TogglePin(bool currentTopmost)
    {
        var next = !currentTopmost;
        LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 标题栏切换窗口置顶 topmost={next}");
        return new TitleBarPinState(next, next);
    }

    public WindowState ToggleMaximize(WindowState current)
    {
        var next = current == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 标题栏切换窗口最大化 current={current} target={next}");
        return next;
    }
}
