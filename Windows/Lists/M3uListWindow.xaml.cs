using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace LibmpvIptvClient
{
    public partial class M3uListWindow : Window
    {
        private ObservableCollection<M3uSource> _items = new ObservableCollection<M3uSource>();
        public M3uListWindow()
        {
            InitializeComponent();
            Loaded += (s, e) =>
            {
                LoadData();
            };
        }
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try { LibmpvIptvClient.Helpers.ThemeHelper.ApplyTitleBarByTheme(this); } catch { }
        }
        void LoadData()
        {
            try
            {
                var list = AppSettings.Current.SavedSources ?? new System.Collections.Generic.List<M3uSource>();
                _items = new ObservableCollection<M3uSource>(list);
                Grid.ItemsSource = _items;
                Diagnostics.Logger.Debug($"[Playlist] 加载 M3U 源列表 count={_items.Count}");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Playlist] 加载 M3U 源列表失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }
        void BtnEdit_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Grid.SelectedItem is M3uSource src)
                {
                    Diagnostics.Logger.Info($"[Playlist] 打开编辑源对话框 name='{src.Name}' url={src.Url} action=edit");
                    var dlg = new EditM3uWindow(src.Name, src.Url, src.EpgUrl) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                    try { LibmpvIptvClient.Helpers.ThemeHelper.ApplyTitleBarByTheme(dlg); } catch { }
                    if (dlg.ShowDialog() == true)
                    {
                        var deleteRequested = dlg.IsDeleteRequested;
                        var urlChanged = false;
                        if (dlg.IsDeleteRequested)
                        {
                            AppSettings.Current.SavedSources.Remove(src);
                        }
                        else
                        {
                            urlChanged = !string.Equals(src.Url, dlg.SourceUrl, StringComparison.Ordinal);
                            src.Name = dlg.SourceName;
                            src.Url = dlg.SourceUrl;
                            src.EpgUrl = dlg.SourceEpgUrl;
                            if (urlChanged) src.Gateway = null;
                        }
                        AppSettings.Current.Save();
                        LoadData();
                        if (deleteRequested)
                            Diagnostics.Logger.Info($"[Playlist] 删除源成功 name='{src.Name}' url={src.Url} action=delete source=edit-dialog");
                        else
                            Diagnostics.Logger.Info($"[Playlist] 编辑源成功 name='{src.Name}' url={src.Url} urlChanged={urlChanged} gatewayCleared={urlChanged}");
                    }
                    else
                    {
                        Diagnostics.Logger.Debug($"[Playlist] 编辑源取消 name='{src.Name}' url={src.Url}");
                    }
                }
                else Diagnostics.Logger.Debug("[Playlist] 编辑源跳过 reason=no-selection");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Playlist] 编辑源失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }
        void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var checkedItems = _items.Where(x => x.IsSelected).ToList();
                if (checkedItems.Count == 0 && Grid.SelectedItems != null && Grid.SelectedItems.Count > 0)
                {
                    checkedItems = Grid.SelectedItems.Cast<M3uSource>().ToList();
                }
                if (checkedItems.Count > 0)
                {
                    foreach (var it in checkedItems)
                    {
                        _items.Remove(it);
                        AppSettings.Current.SavedSources.Remove(it);
                        Diagnostics.Logger.Debug($"[Playlist] 删除源 name='{it.Name}' url={it.Url}");
                    }
                    AppSettings.Current.Save();
                    Diagnostics.Logger.Info($"[Playlist] 删除源完成 count={checkedItems.Count} action=delete");
                }
                else Diagnostics.Logger.Debug("[Playlist] 删除源跳过 reason=no-selection");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Playlist] 删除源失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }
        void BtnSelectAll_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                foreach (var i in _items) i.IsSelected = true;
                Grid.Items.Refresh();
                Diagnostics.Logger.Debug($"[Playlist] 全选源 count={_items.Count}");
            }
            catch (Exception ex) { Diagnostics.Logger.Debug($"[Playlist] 全选源异常 error={ex.GetType().Name} message={ex.Message}"); }
        }
        void BtnInvert_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                foreach (var i in _items) i.IsSelected = !i.IsSelected;
                Grid.Items.Refresh();
                Diagnostics.Logger.Debug($"[Playlist] 反选源 count={_items.Count}");
            }
            catch (Exception ex) { Diagnostics.Logger.Debug($"[Playlist] 反选源异常 error={ex.GetType().Name} message={ex.Message}"); }
        }
        void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { BtnMaximize_Click(sender, e); return; }
            try { DragMove(); } catch { }
        }
        void BtnMinimize_Click(object sender, RoutedEventArgs e) { WindowState = WindowState.Minimized; }
        void BtnMaximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        void BtnClose_Click(object sender, RoutedEventArgs e) { Close(); }
    }
}
