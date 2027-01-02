using System;
using System.Windows;

namespace LibmpvIptvClient
{
    public partial class ShortcutsWindow : Window
    {
        public ShortcutsWindow()
        {
            InitializeComponent();
            // The shortcuts panel floats over the video: use the same dark overlay palette as dark mode
            // so its background/text do not turn light in the light theme.
            try { Helpers.FullscreenOverlayTheme.UseDarkPalette(this, true); } catch { }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
