using System;
using System.Collections.Generic;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

public sealed class MainWindowChannelInteractionActionsViewModel : ViewModelBase
{
    /// <summary>
    /// Resolves the channel row that was clicked for switching. <paramref name="mode"/> decides which
    /// click gesture switches: the first click in single-click mode, the second one in double-click mode.
    /// Returns null when this click must be ignored (wrong click count, or no channel row under the pointer).
    /// </summary>
    public Channel? ResolveClickChannel(int clickCount, Channel? clicked, ChannelSwitchClickMode mode)
    {
        if (clicked == null)
        {
            return null;
        }

        // Single-click mode reacts to the first click, double-click mode to the second one.
        var result = mode == ChannelSwitchClickMode.SingleClick
            ? (clickCount == 1 ? clicked : null)
            : (clickCount == 2 ? clicked : null);
        if (result != null)
        {
            LibmpvIptvClient.Diagnostics.Logger.Debug(
                $"[Channel] 频道列表点击解析 channel={result.Name} clickCount={clickCount} mode={mode}");
        }
        return result;
    }

    public bool ToggleFavorite(Channel channel, Func<Channel, string> computeKey, Action<string, bool> persistFavorite)
    {
        if (channel == null || computeKey == null || persistFavorite == null)
        {
            return false;
        }

        var next = !channel.Favorite;
        channel.Favorite = next;
        var key = computeKey(channel);
        persistFavorite(key, next);
        LibmpvIptvClient.Diagnostics.Logger.Info(
            $"[Channel] 收藏切换 channel={channel.Name} favorite={next} key={key}");
        return true;
    }

    public IReadOnlyList<Channel> BuildFavoriteList(IReadOnlyList<Channel> channels, Func<Channel, string> computeKey)
    {
        var list = new List<Channel>();
        if (channels == null || computeKey == null)
        {
            return list;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in channels)
        {
            if (c?.Favorite != true) continue;
            var key = computeKey(c);
            if (set.Add(key)) list.Add(c);
        }
        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Channel] 构建收藏列表 favorites={list.Count} channels={channels.Count}");
        return list;
    }
}
