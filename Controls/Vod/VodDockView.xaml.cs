using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;

namespace LibmpvIptvClient.Controls.Vod
{
    /// <summary>
    /// Thin view over <see cref="VodDockViewModel"/>: no state of its own, only the search box focus
    /// helper used by the host window when the user asks to search VOD resources, plus the click
    /// forwarding from a result card to the view model command.
    /// </summary>
    public partial class VodDockView : System.Windows.Controls.UserControl
    {
        VodDockViewModel? _vm;

        public VodDockView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            PreviewMouseRightButtonUp += OnPreviewMouseRightButtonUp;
        }

        void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null) _vm.ScrollResetRequested -= OnScrollResetRequested;
            _vm = DataContext as VodDockViewModel;
            if (_vm != null) _vm.ScrollResetRequested += OnScrollResetRequested;
        }

        void OnScrollResetRequested()
        {
            Dispatcher.BeginInvoke(new Action(ResetScrollOffsets), DispatcherPriority.Background);
        }

        void ResetScrollOffsets()
        {
            ScrollToStart(CardsScroll);
            ScrollToStart(HistoryScroll);
            ScrollToStart(FavoritesScroll);
            ScrollToStart(SiteFiltersScroll);
            ScrollToStart(CategoryOptionsScroll);
            ScrollToStart(SecondaryOptionsScroll);
            UpdateCardsArrows();
            UpdateHistoryArrows();
            UpdateFavoritesArrows();
            UpdateChipArrows(SiteFiltersScroll);
            UpdateChipArrows(CategoryOptionsScroll);
            UpdateChipArrows(SecondaryOptionsScroll);
        }

        static void ScrollToStart(ScrollViewer? viewport)
        {
            try
            {
                if (viewport == null) return;
                viewport.ScrollToHorizontalOffset(0);
                viewport.ScrollToVerticalOffset(0);
            }
            catch { }
        }

        void OnCardClick(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is not VodDockViewModel vm) return;
            if (sender is FrameworkElement element && element.DataContext is VodDockCard card)
            {
                e.Handled = true;
                vm.OpenCardCommand.Execute(card);
            }
        }

        void OnPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is not VodDockViewModel vm) return;
            if (VodContextMenuBuilder.TryOpen(this, e.OriginalSource as DependencyObject, vm))
                e.Handled = true;
        }

        void OnCardsScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateCardsArrows();

        void OnCardsSizeChanged(object sender, SizeChangedEventArgs e) => UpdateCardsArrows();

        void OnHistoryScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateHistoryArrows();

        void OnHistorySizeChanged(object sender, SizeChangedEventArgs e) => UpdateHistoryArrows();

        void OnFavoritesScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateFavoritesArrows();

        void OnFavoritesSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFavoritesArrows();

        /// <summary>
        /// Shows the edge handles only while the row can actually scroll in that direction. The card
        /// row is a horizontal ScrollViewer, so the default 118px cards start overflowing once a
        /// result set has more than the panel width worth of hits.
        /// </summary>
        void UpdateCardsArrows() => UpdateRowArrows(CardsScroll, CardsScrollLeft, CardsScrollRight);

        void UpdateHistoryArrows() => UpdateRowArrows(HistoryScroll, HistoryScrollLeft, HistoryScrollRight);

        void UpdateFavoritesArrows() => UpdateRowArrows(FavoritesScroll, FavoritesScrollLeft, FavoritesScrollRight);

        static void UpdateRowArrows(
            ScrollViewer? viewport,
            System.Windows.Controls.Button? left,
            System.Windows.Controls.Button? right)
        {
            try
            {
                if (viewport == null || left == null || right == null) return;
                left.Visibility = viewport.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
                right.Visibility = viewport.HorizontalOffset < viewport.ScrollableWidth - 1
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch { }
        }

        void OnCardsScrollLeftClick(object sender, RoutedEventArgs e) => ScrollRow(CardsScroll, -1);

        void OnCardsScrollRightClick(object sender, RoutedEventArgs e) => ScrollRow(CardsScroll, 1);

        void OnHistoryScrollLeftClick(object sender, RoutedEventArgs e) => ScrollRow(HistoryScroll, -1);

        void OnHistoryScrollRightClick(object sender, RoutedEventArgs e) => ScrollRow(HistoryScroll, 1);

        void OnFavoritesScrollLeftClick(object sender, RoutedEventArgs e) => ScrollRow(FavoritesScroll, -1);

        void OnFavoritesScrollRightClick(object sender, RoutedEventArgs e) => ScrollRow(FavoritesScroll, 1);

        void OnChipScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (sender is ScrollViewer viewport) UpdateChipArrows(viewport);
        }

        void OnChipSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is ScrollViewer viewport) UpdateChipArrows(viewport);
        }

        void OnChipScrollLeftClick(object sender, RoutedEventArgs e) => ScrollChipFromTag(sender, -1);

        void OnChipScrollRightClick(object sender, RoutedEventArgs e) => ScrollChipFromTag(sender, 1);

        void ChipScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not ScrollViewer viewport || viewport.ScrollableWidth <= 0) return;
            var target = Math.Clamp(viewport.HorizontalOffset - e.Delta, 0, viewport.ScrollableWidth);
            viewport.ScrollToHorizontalOffset(target);
            e.Handled = true;
        }

        void ScrollChipFromTag(object sender, int direction)
        {
            if (sender is FrameworkElement { Tag: ScrollViewer viewport })
            {
                try
                {
                    var step = Math.Max(120, viewport.ViewportWidth * 0.7);
                    viewport.ScrollToHorizontalOffset(
                        Math.Clamp(viewport.HorizontalOffset + direction * step, 0, viewport.ScrollableWidth));
                }
                catch { }
            }
        }

        void UpdateChipArrows(ScrollViewer? viewport)
        {
            if (viewport == SiteFiltersScroll)
                UpdateRowArrows(viewport, SiteFiltersScrollLeft, SiteFiltersScrollRight);
            else if (viewport == CategoryOptionsScroll)
                UpdateRowArrows(viewport, CategoryOptionsScrollLeft, CategoryOptionsScrollRight);
            else if (viewport == SecondaryOptionsScroll)
                UpdateRowArrows(viewport, SecondaryOptionsScrollLeft, SecondaryOptionsScrollRight);
        }

        static void ScrollRow(ScrollViewer? viewport, int direction)
        {
            try
            {
                if (viewport == null) return;
                var step = Math.Max(118, viewport.ViewportWidth - 118);
                viewport.ScrollToHorizontalOffset(
                    Math.Clamp(viewport.HorizontalOffset + direction * step, 0, viewport.ScrollableWidth));
            }
            catch { }
        }

        /// <summary>Moves keyboard focus into the keyword box (also expands the dock first).</summary>
        public void FocusSearch()
        {
            if (DataContext is VodDockViewModel vm)
            {
                if (!vm.IsVisible) return;
                vm.IsExpanded = true;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 聚焦搜索输入框 keyword={vm.SearchText}");
            }

            try
            {
                if (SearchBox.IsVisible) SearchBox.Focus();
            }
            catch { }
        }

    }
}
