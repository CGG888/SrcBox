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
        readonly VodScrollAnimator _scrollAnimator = new();

        public VodDockView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            PreviewMouseRightButtonUp += OnPreviewMouseRightButtonUp;
        }

        void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null) _vm.ScrollResetRequested -= OnScrollResetRequested;
            _scrollAnimator.StopAll();
            _vm = DataContext as VodDockViewModel;
            if (_vm != null) _vm.ScrollResetRequested += OnScrollResetRequested;
        }

        void OnScrollResetRequested()
        {
            Dispatcher.BeginInvoke(new Action(ResetScrollOffsets), DispatcherPriority.Background);
        }

        void ResetScrollOffsets()
        {
            _scrollAnimator.StopAll();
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
        /// The arrow buttons live in their own side rails around each horizontal ScrollViewer, so
        /// they never cover a card or a filter chip. Rails only appear while the row overflows.
        /// </summary>
        void UpdateCardsArrows() => UpdateRowArrows(CardsScroll, CardsScrollLeft, CardsScrollRight, 28);

        void UpdateHistoryArrows() => UpdateRowArrows(HistoryScroll, HistoryScrollLeft, HistoryScrollRight, 28);

        void UpdateFavoritesArrows() => UpdateRowArrows(FavoritesScroll, FavoritesScrollLeft, FavoritesScrollRight, 28);

        static void UpdateRowArrows(
            ScrollViewer? viewport,
            System.Windows.Controls.Button? left,
            System.Windows.Controls.Button? right,
            double railWidth)
            => VodScrollRail.Update(viewport, left, right, railWidth);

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
            // Wheel input must track immediately; a running rail animation would fight it.
            _scrollAnimator.Stop(viewport);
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
                    var target = Math.Clamp(
                        viewport.HorizontalOffset + direction * step, 0, Math.Max(0, viewport.ScrollableWidth));
                    _scrollAnimator.ScrollTo(viewport, target);
                }
                catch { }
            }
        }

        void UpdateChipArrows(ScrollViewer? viewport)
        {
            if (viewport == SiteFiltersScroll)
                UpdateRowArrows(viewport, SiteFiltersScrollLeft, SiteFiltersScrollRight, 24);
            else if (viewport == CategoryOptionsScroll)
                UpdateRowArrows(viewport, CategoryOptionsScrollLeft, CategoryOptionsScrollRight, 24);
            else if (viewport == SecondaryOptionsScroll)
                UpdateRowArrows(viewport, SecondaryOptionsScrollLeft, SecondaryOptionsScrollRight, 24);
        }

        void ScrollRow(ScrollViewer? viewport, int direction)
        {
            try
            {
                if (viewport == null) return;
                const double pitch = 128; // 118px card + 10px margin
                var current = viewport.HorizontalOffset;
                var max = Math.Max(0, viewport.ScrollableWidth);
                var cardsPerPage = Math.Max(1, (int)Math.Floor(viewport.ViewportWidth / pitch));
                var step = cardsPerPage * pitch;
                // Start from the nearest card boundary so a page always lands on a card edge.
                var snapped = Math.Round(current / pitch) * pitch;
                var baseOffset = snapped <= max + 0.5 ? snapped : Math.Floor(current / pitch) * pitch;
                baseOffset = Math.Clamp(baseOffset, 0, max);
                var target = Math.Clamp(baseOffset + direction * step, 0, max);
                if (Math.Abs(target - current) < 0.5)
                    target = Math.Clamp(current + direction * step, 0, max);
                _scrollAnimator.ScrollTo(viewport, target);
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
