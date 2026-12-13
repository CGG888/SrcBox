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

        /// <summary>Moves keyboard focus into the keyword box (also expands the dock first).</summary>
        public void FocusSearch()
        {
            if (DataContext is VodDockViewModel vm)
            {
                if (!vm.IsVisible) return;
                vm.IsExpanded = true;
            }

            SearchBox.Focus();
        }
    }
}
