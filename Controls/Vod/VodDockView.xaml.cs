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

        /// <summary>
        /// Shows the edge handles only while the row can actually scroll in that direction. The card
        /// row is a horizontal ScrollViewer, so the default 118px cards start overflowing once a
        /// result set has more than the panel width worth of hits.
        /// </summary>
        void UpdateCardsArrows()
        {
            try
            {
                var viewport = CardsScroll;
                if (viewport == null || CardsScrollLeft == null || CardsScrollRight == null) return;
                CardsScrollLeft.Visibility = viewport.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
                CardsScrollRight.Visibility = viewport.HorizontalOffset < viewport.ScrollableWidth - 1
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch { }
        }

        void OnCardsScrollLeftClick(object sender, RoutedEventArgs e) => ScrollCards(-1);

        void OnCardsScrollRightClick(object sender, RoutedEventArgs e) => ScrollCards(1);

        void ScrollCards(int direction)
        {
            try
            {
                var viewport = CardsScroll;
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
                if (vm.IsDrawer) vm.IsDrawerOpen = true;
                else vm.IsExpanded = true;
            }

            try
            {
                if (SearchBox.IsVisible) SearchBox.Focus();
            }
            catch { }
        }

        /// <summary>
        /// Drawer mode keeps its hit list in the side panel, so clicking the compact bar's keyword
        /// box must reveal that panel instead of leaving the user with an invisible result set.
        /// </summary>
        void OnSearchBoxPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is not VodDockViewModel vm || !vm.IsDrawer) return;
            vm.IsDrawerOpen = true;
        }
    }
}
