using System;
using System.Windows.Controls;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    /// <summary>
    /// Keeps the channel drawer's ListBox selections on the channel that is currently playing.
    /// Single-click switch mode handles the preview mouse-down before the ListBox can select the clicked
    /// row, so without this the card frame stayed on the previously selected channel while double-click
    /// moved it on its first click. Syncing from the playing channel covers both gestures and every other
    /// playback entry point (auto-play, context menu, web remote).
    /// </summary>
    public static class ChannelListSelection
    {
        /// <summary>
        /// Selects <paramref name="channel"/> in <paramref name="list"/> when the list contains it, otherwise
        /// clears a stale channel selection. Does nothing for a null list.
        /// </summary>
        public static void Sync(System.Windows.Controls.ListBox? list, Channel? channel)
        {
            if (list == null) return;
            try
            {
                Channel? match = null;
                if (channel != null)
                {
                    foreach (var item in list.Items)
                    {
                        if (ReferenceEquals(item, channel))
                        {
                            match = channel;
                            break;
                        }
                    }
                }

                if (match != null)
                {
                    if (!ReferenceEquals(list.SelectedItem, match))
                    {
                        list.SelectedItem = match;
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Channel] 同步频道列表选中 channel={match.Name} matched=true");
                    }
                }
                else if (list.SelectedItem is Channel)
                {
                    var previous = ((Channel)list.SelectedItem).Name;
                    list.SelectedItem = null;
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Channel] 清除频道列表选中 previous={previous} matched=false");
                }
            }
            catch { }
        }
    }
}
