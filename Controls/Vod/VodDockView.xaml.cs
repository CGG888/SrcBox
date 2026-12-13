using System.Windows.Controls;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;

namespace LibmpvIptvClient.Controls.Vod
{
    /// <summary>
    /// Thin view over <see cref="VodDockViewModel"/>: no state of its own, only the search box focus
    /// helper used by the host window when the user asks to search VOD resources.
    /// </summary>
    public partial class VodDockView : System.Windows.Controls.UserControl
    {
        public VodDockView()
        {
            InitializeComponent();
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
