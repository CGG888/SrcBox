using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;

namespace LibmpvIptvClient.Controls.Vod;

/// <summary>
/// The dedicated VOD drawer shown to the right of the video when Settings -> VOD uses the drawer
/// position. It is intentionally separate from the channel list drawer: opening it never collapses
/// the channel panel, and it binds the same <c>VodDockViewModel</c> as the bottom dock.
/// </summary>
public partial class VodDrawerPanel : System.Windows.Controls.UserControl
{
    VodDockViewModel? _vm;
    readonly VodScrollAnimator _scrollAnimator = new();

    public VodDrawerPanel()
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

    void OnPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not VodDockViewModel vm) return;
        if (VodContextMenuBuilder.TryOpen(this, e.OriginalSource as DependencyObject, vm))
            e.Handled = true;
    }

    void OnScrollResetRequested()
    {
        Dispatcher.BeginInvoke(new Action(ResetScrollOffsets), DispatcherPriority.Background);
    }

    void ResetScrollOffsets()
    {
        _scrollAnimator.StopAll();
        ScrollToStart(DrawerResultsScroll);
        ScrollToStart(DrawerHistoryScroll);
        ScrollToStart(DrawerFavoritesScroll);
        UpdateChipArrows(DrawerSiteScroll);
        UpdateChipArrows(DrawerCategoryScroll);
        UpdateChipArrows(DrawerSecondaryScroll);
    }

    static void ScrollToStart(ScrollViewer? viewport)
    {
        try
        {
            if (viewport == null) return;
            viewport.ScrollToVerticalOffset(0);
            viewport.ScrollToHorizontalOffset(0);
        }
        catch { }
    }

    void ChipScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewport || viewport.ScrollableWidth <= 0) return;
        // Wheel input must track immediately; a running rail animation would fight it.
        _scrollAnimator.Stop(viewport);
        var target = Math.Clamp(viewport.HorizontalOffset - e.Delta, 0, viewport.ScrollableWidth);
        viewport.ScrollToHorizontalOffset(target);
        e.Handled = true;
    }

    void ChipScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer viewport) UpdateChipArrows(viewport);
    }

    void ChipScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is ScrollViewer viewport) UpdateChipArrows(viewport);
    }

    void ChipScrollLeftClick(object sender, RoutedEventArgs e) => ScrollChipFromTag(sender, -1);

    void ChipScrollRightClick(object sender, RoutedEventArgs e) => ScrollChipFromTag(sender, 1);

    void ScrollChipFromTag(object sender, int direction)
    {
        if (sender is FrameworkElement { Tag: ScrollViewer viewport })
            ScrollChip(viewport, direction);
    }

    void ScrollChip(ScrollViewer viewport, int direction)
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

    void UpdateChipArrows(ScrollViewer? viewport)
    {
        if (viewport == null) return;
        System.Windows.Controls.Button? left = viewport == DrawerSiteScroll
            ? DrawerSiteScrollLeft
            : viewport == DrawerCategoryScroll
                ? DrawerCategoryScrollLeft
                : viewport == DrawerSecondaryScroll ? DrawerSecondaryScrollLeft : null;
        System.Windows.Controls.Button? right = viewport == DrawerSiteScroll
            ? DrawerSiteScrollRight
            : viewport == DrawerCategoryScroll
                ? DrawerCategoryScrollRight
                : viewport == DrawerSecondaryScroll ? DrawerSecondaryScrollRight : null;
        if (left == null || right == null) return;
        VodScrollRail.Update(viewport, left, right, 24);
    }
}
