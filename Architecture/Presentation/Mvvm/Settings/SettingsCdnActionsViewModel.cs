using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed class SettingsCdnActionsViewModel : ViewModelBase
{
    private readonly SettingsCdnViewModel _cdnViewModel;

    public SettingsCdnActionsViewModel(SettingsCdnViewModel cdnViewModel)
    {
        _cdnViewModel = cdnViewModel;
    }

    public string? AddFromInput(string? rawInput)
    {
        var text = (rawInput ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            Logger.Debug("[Settings] CDN 添加忽略: section=cdn reason=empty_input outcome=noop");
            return null;
        }

        _cdnViewModel.AddCdn(text);
        Logger.Debug($"[Settings] CDN 添加动作完成: section=cdn url={text} count={_cdnViewModel.CdnList.Count}");
        return string.Empty;
    }

    public void RemoveSelected(System.Collections.IList? selectedItems)
    {
        if (selectedItems == null || selectedItems.Count == 0)
            Logger.Debug("[Settings] CDN 删除忽略: section=cdn reason=no_selection outcome=noop");
        _cdnViewModel.RemoveCdn(selectedItems);
    }

    public void MoveUp(object? selectedItem)
    {
        if (selectedItem is not string)
            Logger.Debug("[Settings] CDN 上移忽略: section=cdn reason=invalid_selection outcome=noop");
        _cdnViewModel.MoveUp(selectedItem as string);
    }

    public void MoveDown(object? selectedItem)
    {
        if (selectedItem is not string)
            Logger.Debug("[Settings] CDN 下移忽略: section=cdn reason=invalid_selection outcome=noop");
        _cdnViewModel.MoveDown(selectedItem as string);
    }

    public async Task RunSpeedTestAsync()
    {
        Logger.Debug($"[Settings] CDN 测速动作开始: section=cdn count={_cdnViewModel.CdnList.Count}");
        await _cdnViewModel.RunSpeedTestAsync().ConfigureAwait(true);
    }
}
