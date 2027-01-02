using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Helpers;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfApplication = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;

namespace LibmpvIptvClient.Controls.Vod
{
    /// <summary>
    /// Builds the VOD-specific right-click menus for both the bottom dock and the right drawer.
    /// Nothing here routes through the player menu: the search box gets its own editing menu, and
    /// cards, history rows and empty panel areas each get actions that belong to the resource panel.
    /// </summary>
    internal static class VodContextMenuBuilder
    {
        static readonly WpfFontFamily IconFont = new WpfFontFamily("Segoe MDL2 Assets");

        /// <summary>Resolves the context under the pointer, opens the matching menu and reports whether it was handled.</summary>
        public static bool TryOpen(FrameworkElement owner, DependencyObject? source, VodDockViewModel vm)
        {
            try
            {
                var node = source;
                FrameworkElement? target = null;
                WpfTextBox? box = null;
                VodDockCard? card = null;
                VodHistoryItem? history = null;

                while (node != null)
                {
                    if (node is WpfTextBox textBox)
                    {
                        box = textBox;
                        target = textBox;
                        break;
                    }

                    if (node is FrameworkElement fe)
                    {
                        target ??= fe;
                        if (card == null && history == null)
                        {
                            if (fe.DataContext is VodDockCard c)
                            {
                                card = c;
                                target = fe;
                            }
                            else if (fe.DataContext is VodHistoryItem h)
                            {
                                history = h;
                                target = fe;
                            }
                        }
                    }

                    node = GetParent(node);
                }

                ContextMenu menu;
                string menuKind;
                if (box != null) { menu = BuildForSearchBox(vm, box); menuKind = "search-box"; }
                else if (card != null) { menu = BuildForCard(vm, card); menuKind = "card"; }
                else if (history != null) { menu = BuildForHistory(vm, history); menuKind = "history"; }
                else
                {
                    menu = BuildForPanel(vm);
                    target = owner;
                    menuKind = "panel";
                }

                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 打开右键菜单 target={menuKind}");
                Open(menu, target ?? owner);
                return true;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 打开右键菜单失败 error={ex.Message}");
                return false;
            }
        }

        static DependencyObject? GetParent(DependencyObject node)
        {
            try
            {
                var parent = VisualTreeHelper.GetParent(node);
                if (parent != null) return parent;
            }
            catch
            {
                // Content elements such as Run are not Visuals; fall back to the logical tree.
            }

            try { return LogicalTreeHelper.GetParent(node); }
            catch { return null; }
        }

        static void Open(ContextMenu menu, FrameworkElement target)
        {
            try
            {
                menu.PlacementTarget = target;
                menu.Placement = PlacementMode.MousePoint;
                menu.IsOpen = true;
            }
            catch { }
        }

        // ----------------------------------------------------------------- search box

        public static ContextMenu BuildForSearchBox(VodDockViewModel vm, WpfTextBox box)
        {
            var menu = CreateMenu();
            menu.Items.Add(CommandItem("Ctrl+X", "\uE8C6", ApplicationCommands.Cut, box, ResxLocalizer.Get("Vod_Menu_Cut", "剪切"), vm.HasSearchText));
            menu.Items.Add(CommandItem("Ctrl+C", "\uE8C8", ApplicationCommands.Copy, box, ResxLocalizer.Get("Vod_Menu_Copy", "复制"), vm.HasSearchText));
            menu.Items.Add(CommandItem("Ctrl+V", "\uE77F", ApplicationCommands.Paste, box, ResxLocalizer.Get("Vod_Menu_Paste", "粘贴")));
            menu.Items.Add(CommandItem("Ctrl+A", "\uE8B3", ApplicationCommands.SelectAll, box, ResxLocalizer.Get("Vod_Menu_SelectAll", "全选"), vm.HasSearchText));

            var selected = box.SelectedText;
            if (!string.IsNullOrWhiteSpace(selected))
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(
                    ResxLocalizer.Get("Vod_Menu_SearchSelected", "搜索所选内容"),
                    "\uE721",
                    () =>
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 搜索所选内容 keyword={selected.Trim()}");
                        vm.SearchText = selected.Trim();
                        vm.SearchNowCommand.Execute(null);
                    }));
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_ClearSearch", "清空搜索"),
                "\uE711",
                () => vm.ClearSearchCommand.Execute(null),
                enabled: vm.HasSearchText));
            return menu;
        }

        // ----------------------------------------------------------------- cards

        public static ContextMenu BuildForCard(VodDockViewModel vm, VodDockCard card)
        {
            var menu = CreateMenu();
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_ViewDetails", "查看详情"),
                "\uE946",
                () => vm.OpenCardCommand.Execute(card)));

            var favoriteLabel = card.IsFavorite
                ? ResxLocalizer.Get("Vod_Menu_FavoriteRemove", "取消收藏")
                : ResxLocalizer.Get("Vod_Menu_FavoriteAdd", "收藏");
            menu.Items.Add(Item(
                favoriteLabel,
                card.IsFavorite ? "\uE735" : "\uE734",
                () => vm.ToggleFavoriteCommand.Execute(card)));

            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_CopyTitle", "复制标题"),
                "\uE8C8",
                () => CopyTitle(card.Title)));

            menu.Items.Add(new Separator());
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_Refresh", "刷新"),
                "\uE72C",
                () => vm.RefreshCommand.Execute(null)));
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_Collapse", "收起面板"),
                "\uE70E",
                () => vm.CollapseCommand.Execute(null)));
            return menu;
        }

        // ----------------------------------------------------------------- history

        public static ContextMenu BuildForHistory(VodDockViewModel vm, VodHistoryItem item)
        {
            var menu = CreateMenu();
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_Watch", "继续观看"),
                "\uE768",
                () => vm.HistoryOpenCommand.Execute(item)));

            var favoriteLabel = item.IsFavorite
                ? ResxLocalizer.Get("Vod_Menu_FavoriteRemove", "取消收藏")
                : ResxLocalizer.Get("Vod_Menu_FavoriteAdd", "收藏");
            menu.Items.Add(Item(
                favoriteLabel,
                item.IsFavorite ? "\uE735" : "\uE734",
                () => vm.ToggleFavoriteCommand.Execute(item)));

            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_CopyTitle", "复制标题"),
                "\uE8C8",
                () => CopyTitle(item.Title)));

            menu.Items.Add(new Separator());
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_RemoveHistory", "从观看历史中移除"),
                "\uE74D",
                () => vm.RemoveHistoryCommand.Execute(item)));
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_Collapse", "收起面板"),
                "\uE70E",
                () => vm.CollapseCommand.Execute(null)));
            return menu;
        }

        // ----------------------------------------------------------------- empty areas

        public static ContextMenu BuildForPanel(VodDockViewModel vm)
        {
            var menu = CreateMenu();
            menu.Items.Add(TabItem(ResxLocalizer.Get("Vod_Dock_TabSearch", "搜索资源"), "\uE721", vm.ShowSearchCommand, vm.IsSearchView));
            menu.Items.Add(TabItem(ResxLocalizer.Get("Vod_Dock_TabHistory", "观看历史"), "\uE81C", vm.ShowHistoryCommand, vm.IsHistoryView));
            menu.Items.Add(TabItem(ResxLocalizer.Get("Vod_Dock_TabFavorites", "我的收藏"), "\uE734", vm.ShowFavoritesCommand, vm.IsFavoritesView));
            menu.Items.Add(TabItem(ResxLocalizer.Get("Vod_Dock_TabCategory", "分类浏览"), "\uE8FD", vm.ShowCategoryCommand, vm.IsCategoryView));

            menu.Items.Add(new Separator());
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_Refresh", "刷新"),
                "\uE72C",
                () => vm.RefreshCommand.Execute(null)));
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Dock_Manage", "管理采集站"),
                "\uE713",
                () => vm.ManageSitesCommand.Execute(null)));
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_PlaybackProxySettings", "点播代理设置…"),
                "\uE774",
                () => vm.OpenPlaybackProxySettingsCommand.Execute(null)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(
                ResxLocalizer.Get("Vod_Menu_Collapse", "收起面板"),
                "\uE70E",
                () => vm.CollapseCommand.Execute(null)));
            return menu;
        }

        // ----------------------------------------------------------------- helpers

        static ContextMenu CreateMenu()
        {
            var menu = new ContextMenu();
            var style = WpfApplication.Current?.TryFindResource(typeof(ContextMenu)) as Style;
            if (style != null) menu.Style = style;
            return menu;
        }

        static MenuItem CommandItem(string gesture, string glyph, ICommand command, IInputElement target, string header, bool enabled = true)
        {
            var item = Item(header, glyph, null, gesture, enabled);
            item.Command = command;
            item.CommandTarget = target;
            return item;
        }

        static MenuItem TabItem(string header, string glyph, ICommand command, bool active)
        {
            var item = Item(header, glyph, () => command.Execute(null));
            item.IsChecked = active;
            return item;
        }

        static MenuItem Item(string header, string glyph, Action? action, string? gesture = null, bool enabled = true)
        {
            var item = new MenuItem
            {
                Header = header,
                InputGestureText = gesture ?? string.Empty,
                IsEnabled = enabled,
                Icon = string.IsNullOrEmpty(glyph)
                    ? null
                    : new TextBlock
                    {
                        Text = glyph,
                        FontFamily = IconFont,
                        FontSize = 12
                    }
            };

            var style = WpfApplication.Current?.TryFindResource(typeof(MenuItem)) as Style;
            if (style != null) item.Style = style;

            if (action != null)
            {
                item.Click += (_, _) =>
                {
                    try { action(); }
                    catch (Exception ex)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 右键菜单动作异常 header={header} error={ex.Message}");
                    }
                };
            }

            return item;
        }

        static void CopyTitle(string? title)
        {
            try
            {
                if (string.IsNullOrEmpty(title)) return;
                WpfClipboard.SetText(title);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 复制标题成功 title={title}");
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 复制标题失败 title={title} error={ex.Message}");
            }
        }
    }
}
