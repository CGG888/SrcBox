using System.Windows.Controls;

namespace LibmpvIptvClient.Controls.Vod;

/// <summary>
/// The dedicated VOD drawer shown to the right of the video when Settings â†?VOD uses the drawer
/// position. It is intentionally separate from the channel list drawer: opening it never collapses
/// the channel panel, and it binds the same <c>VodDockViewModel</c> as the bottom dock.
/// </summary>
public partial class VodDrawerPanel : System.Windows.Controls.UserControl
{
    public VodDrawerPanel()
    {
        InitializeComponent();
    }
}
