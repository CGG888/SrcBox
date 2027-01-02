using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow
{
    public class MainWindowSourceLoaderViewModel : ViewModelBase
    {
        public async Task<(List<Channel> channels, string? tvgUrl)> LoadChannelsAsync(
            ChannelService channelService,
            string m3uUrl,
            Action<string> logAction,
            bool forceRefresh = false)
        {
            if (channelService == null || string.IsNullOrWhiteSpace(m3uUrl))
                return (new List<Channel>(), null);

            logAction?.Invoke("加载频道 " + m3uUrl);
            var (channels, tvgUrl) = await channelService.LoadChannelsAsync(m3uUrl, true, forceRefresh);
            
            if (channels.Count == 0)
            {
                logAction?.Invoke("未解析到频道");
            }
            else
            {
                logAction?.Invoke("解析频道数量 " + channels.Count);
            }

            return (channels, tvgUrl);
        }

        public List<Channel> LoadSingleStream(string url, string streamLabel)
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Channel] 加载单流播放源 label={streamLabel} url={url}");
            var channels = new List<Channel>();
            var ch = new Channel 
            { 
                Name = streamLabel, 
                Tag = new Source { Url = url },
                Group = streamLabel,
                Logo = "/srcbox.png"
            };
            ch.Sources = new List<Source> { (Source)ch.Tag };
            channels.Add(ch);
            return channels;
        }

        public void UpdateLastSource(string m3uPath, M3uSource src)
        {
            if (!string.IsNullOrEmpty(m3uPath))
            {
                AppSettings.Current.LastLocalM3uPath = m3uPath;
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 更新上次播放源 type=local path={m3uPath}");
            }
            else if (src != null)
            {
                AppSettings.Current.LastLocalM3uPath = "";
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 更新上次播放源 type=saved name={src.Name} url={src.Url}");
                if (AppSettings.Current.SavedSources != null)
                {
                    foreach (var s in AppSettings.Current.SavedSources)
                    {
                        s.IsSelected = (s == src);
                    }
                }
            }
            AppSettings.Current.Save();
        }

        // ---- Per-playlist channel memory -------------------------------------------------
        // Each saved playlist remembers the channel the user last watched in it. Switching back to a
        // playlist resumes that channel instead of leaving the previous playlist's channel playing.

        private string _pendingRestoreUrl = "";
        private string _pendingRestoreChannelKey = "";

        /// <summary>Arms the memory restore for a playlist the user switched to. Only an explicit
        /// switch arms it, so auto-loading a playlist (e.g. at startup) never starts playback.</summary>
        public void ArmChannelRestore(M3uSource? src)
        {
            _pendingRestoreUrl = src?.Url ?? "";
            _pendingRestoreChannelKey = src?.LastChannelKey ?? "";
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 准备恢复播放列表上次频道 source={_pendingRestoreUrl} key={_pendingRestoreChannelKey}");
        }

        /// <summary>Returns the channel key to restore for the playlist that just finished loading and
        /// clears the arming state. Returns an empty string when this load was not an armed switch.</summary>
        public string TakePendingRestoreKey(string? loadedUrl)
        {
            var armedUrl = _pendingRestoreUrl;
            var key = _pendingRestoreChannelKey;
            _pendingRestoreUrl = "";
            _pendingRestoreChannelKey = "";
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(loadedUrl)) return "";
            var matched = string.Equals(armedUrl, loadedUrl, StringComparison.OrdinalIgnoreCase);
            if (!matched)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 忽略不匹配的频道恢复 armedUrl={armedUrl} loadedUrl={loadedUrl}");
                return "";
            }
            return key;
        }

        /// <summary>Drops any armed channel restore without consuming it. Startup calls this before the
        /// silent auto-load so a stray arm (e.g. from a previous playlist switch) can never start
        /// playback at launch.</summary>
        public void ClearPendingRestore()
        {
            if (!string.IsNullOrWhiteSpace(_pendingRestoreUrl))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 清除未消费的频道恢复 source={_pendingRestoreUrl} key={_pendingRestoreChannelKey}");
            }
            _pendingRestoreUrl = "";
            _pendingRestoreChannelKey = "";
        }

        /// <summary>Persists the channel the user is watching under the playlist it came from. A null
        /// channel is a no-op: stopping playback must not erase what the playlist remembers.</summary>
        public void RememberChannel(string? sourceUrl, Channel? channel)
        {
            if (channel == null) return;
            if (!AppSettings.Current.RememberChannelPerPlaylist) return;
            try
            {
                if (ApplyRememberedChannel(AppSettings.Current.SavedSources, sourceUrl, UserDataStore.ComputeChannelKey(channel)))
                {
                    AppSettings.Current.Save();
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 记住播放列表上次频道 url={sourceUrl} channel={channel.Name} key={UserDataStore.ComputeChannelKey(channel)}");
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Playlist] 记住播放列表上次频道失败 url={sourceUrl} channel={channel.Name} error={ex.GetType().Name} message={ex.Message}");
            }
        }

        /// <summary>Writes <paramref name="channelKey"/> onto the saved playlist with
        /// <paramref name="sourceUrl"/>. Returns true when the stored value changed (caller saves).</summary>
        public static bool ApplyRememberedChannel(List<M3uSource>? sources, string? sourceUrl, string? channelKey)
        {
            if (sources == null || string.IsNullOrWhiteSpace(sourceUrl)) return false;
            var src = sources.FirstOrDefault(s => string.Equals(s.Url, sourceUrl, StringComparison.OrdinalIgnoreCase));
            if (src == null) return false;
            var key = channelKey ?? "";
            if (string.Equals(src.LastChannelKey, key, StringComparison.Ordinal)) return false;
            src.LastChannelKey = key;
            return true;
        }

        /// <summary>Finds the channel a stored memory key points at, or null when it is gone.</summary>
        public static Channel? FindChannelByKey(IEnumerable<Channel>? channels, string? channelKey)
        {
            if (channels == null || string.IsNullOrWhiteSpace(channelKey)) return null;
            return channels.FirstOrDefault(c =>
                string.Equals(UserDataStore.ComputeChannelKey(c), channelKey, StringComparison.Ordinal));
        }

        /// <summary>
        /// Playback url of a playlist entry: the "$quality" suffix is dropped and a non ascii path is
        /// percent-encoded. Shared with <see cref="LibmpvIptvClient.Services.ArchiveUrlBuilder"/> so
        /// replay/timeshift append to the same url the player opens.
        /// </summary>
        public string SanitizeUrl(string input) => LibmpvIptvClient.Services.PlayUrlSanitizer.Clean(input)!;

        /// <summary>
        /// True when the url addresses an IPTV multicast stream: a udp/rtp socket or a proxy path
        /// such as "/rtp/233.50.201.118:5140". Any IPv4 multicast address (224.0.0.0/4) counts:
        /// China Telecom IPTV uses 233.x/234.x as well as 239.x, and only recognizing 239.x made
        /// those channels look unicast (no FCC prefetch, wrong log stream type, issue #50).
        /// </summary>
        public bool IsMulticast(string url)
        {
            try
            {
                if (string.IsNullOrEmpty(url)) return false;
                var s = url.ToLowerInvariant();
                if (!s.StartsWith("udp://") && !s.StartsWith("rtp://") &&
                    !s.Contains("/rtp/") && !s.Contains("/udp/"))
                    return false;
                // A proxy url puts the player-facing host first and the multicast group in the path,
                // e.g. "http://192.168.88.254:8089/rtp/239.77.1.158:5146": inspect every candidate,
                // not just the first one, or the proxy address hides the multicast address (#50).
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                    url, @"(?:^|[/@,])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?=[:?/&#]|$)"))
                {
                    if (!int.TryParse(m.Groups[1].Value, out var first) || first < 224 || first > 239) continue;
                    var valid = true;
                    for (var i = 2; i <= 4; i++)
                    {
                        if (!int.TryParse(m.Groups[i].Value, out var octet) || octet > 255) { valid = false; break; }
                    }
                    if (valid) return true;
                }
                return false;
            }
            catch { }
            return false;
        }

        public List<Source> BuildSourcesForChannel(Channel ch, List<Channel> allChannels)
        {
            var list = new List<Source>();
            if (ch.Sources != null) 
            {
                foreach (var s in ch.Sources) 
                {
                    if (!list.Exists(x => string.Equals(x.Url, s.Url, StringComparison.OrdinalIgnoreCase))) 
                        list.Add(s);
                }
            }

            if (allChannels != null)
            {
                foreach (var c in allChannels)
                {
                    if (c == null) continue;
                    if (string.Equals(c.Name, ch.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        if (c.Sources != null)
                        {
                            foreach (var s in c.Sources)
                            {
                                if (!list.Exists(x => string.Equals(x.Url, s.Url, StringComparison.OrdinalIgnoreCase))) 
                                    list.Add(s);
                            }
                        }
                        if (c.Tag != null && !list.Exists(x => string.Equals(x.Url, c.Tag.Url, StringComparison.OrdinalIgnoreCase))) 
                            list.Add(c.Tag);
                    }
                }
            }
            return list;
        }
    }
}
