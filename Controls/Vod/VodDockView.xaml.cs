using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        public VodDockView()
        {
            InitializeComponent();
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

        void OnCardsScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateCardsArrows();

        void OnCardsSizeChanged(object sender, SizeChangedEventArgs e) => UpdateCardsArrows();

        void OnHistoryScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateHistoryArrows();

        void OnHistorySizeChanged(object sender, SizeChangedEventArgs e) => UpdateHistoryArrows();

        /// <summary>
        /// Shows the edge handles only while the row can actually scroll in that direction. The card
        /// row is a horizontal ScrollViewer, so the default 118px cards start overflowing once a
        /// result set has more than the panel width worth of hits.
        /// </summary>
        void UpdateCardsArrows() => UpdateRowArrows(CardsScroll, CardsScrollLeft, CardsScrollRight);

        void UpdateHistoryArrows() => UpdateRowArrows(HistoryScroll, HistoryScrollLeft, HistoryScrollRight);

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
            }

            try
            {
                if (SearchBox.IsVisible) SearchBox.Focus();
            }
            catch { }
        }

    }
}
