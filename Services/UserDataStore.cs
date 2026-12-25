using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public class UserDataStore
    {
        private const int CurrentVersion = 1;
        private const int HistoryLimit = 200;
        private readonly string _path;
        private readonly object _saveLock = new object();
        private UserData _data = new UserData();

        /// <summary>Shared lock so background evidence writes serialize with atomic Save.</summary>
        internal object SyncRoot => _saveLock;

        public UserDataStore(string? baseDir = null)
        {
            var dir = baseDir ?? AppDomain.CurrentDomain.BaseDirectory;
            _path = Path.Combine(dir, "user_data.json");
            Load();
        }

        static UserData ReadDataFile(string path)
        {
            var json = File.ReadAllText(path);
            var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var data = JsonSerializer.Deserialize<UserData>(json, opt);
            if (data == null) throw new InvalidDataException($"{Path.GetFileName(path)} deserialized to null");
            return data;
        }

        static void Normalize(UserData data)
        {
            if (data.Version <= 0) data.Version = CurrentVersion;
            data.Favorites ??= new List<string>();
            data.History ??= new List<HistoryItem>();
            data.PreferredSources ??= new Dictionary<string, string>();
            data.AspectRatios ??= new Dictionary<string, string>();
        }

        public void Load()
        {
            UserData? loaded = null;
            if (File.Exists(_path))
            {
                try
                {
                    loaded = ReadDataFile(_path);
                }
                catch (Exception ex)
                {
                    Logger.Error("[UserDataStore.Load] " + ex);
                    // Keep the damaged file for diagnosis, then recover from the previous atomic save.
                    try { File.Copy(_path, _path + ".broken", overwrite: true); } catch { }
                    var backup = _path + ".bak";
                    if (File.Exists(backup))
                    {
                        try
                        {
                            loaded = ReadDataFile(backup);
                            Logger.Warn("[UserDataStore.Load] 已从 user_data.json.bak 恢复");
                            try { File.Copy(backup, _path, overwrite: true); } catch { }
                        }
                        catch (Exception backupEx)
                        {
                            Logger.Error("[UserDataStore.Load] 备份同样无法读取: " + backupEx.Message);
                        }
                    }
                }
            }

            _data = loaded ?? new UserData();
            Normalize(_data);
            Logger.Debug($"[UserDataStore.Load] favorites={_data.Favorites.Count} history={_data.History.Count} preferredSources={_data.PreferredSources.Count}");
        }

        public void Save()
        {
            lock (_saveLock)
            {
                var tmp = _path + ".tmp";
                try
                {
                    _data.Version = CurrentVersion;
                    var dir = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    var json = JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
                    if (File.Exists(_path))
                    {
                        try { File.Replace(tmp, _path, _path + ".bak", ignoreMetadataErrors: true); }
                        catch { File.Copy(tmp, _path, overwrite: true); }
                    }
                    else
                    {
                        File.Move(tmp, _path);
                    }
                    try { File.Delete(tmp); } catch { }
                    Logger.Trace($"[UserDataStore.Save] favorites={_data.Favorites.Count} history={_data.History.Count}");
                }
                catch (Exception ex)
                {
                    try { File.Delete(tmp); } catch { }
                    Logger.Error("[UserDataStore.Save] " + ex.ToString());
                }
            }
        }

        public static string ComputeKey(Channel ch, string? url = null)
        {
            if (!string.IsNullOrWhiteSpace(ch.TvgId)) return ch.TvgId.Trim();
            var u = url ?? ch.Tag?.Url ?? (ch.Sources?.FirstOrDefault()?.Url ?? "");
            return $"{(ch.Name ?? "").Trim()}|{(u ?? "").Trim()}";
        }

        /// <summary>
        /// Stable per-channel key for per-channel user preferences. Unlike <see cref="ComputeKey"/> it
        /// never depends on the currently selected source variant, so a remembered source can be found
        /// again on the next playback or after a restart.
        /// </summary>
        public static string ComputeChannelKey(Channel ch)
        {
            if (!string.IsNullOrWhiteSpace(ch.TvgId)) return ch.TvgId.Trim();
            var first = ch.Sources?.FirstOrDefault(s => s != null && !string.IsNullOrWhiteSpace(s.Url))?.Url;
            return $"{(ch.Name ?? "").Trim()}|{(first ?? "").Trim()}";
        }

        public bool IsFavorite(string key) => _data.Favorites.Contains(key, StringComparer.OrdinalIgnoreCase);

        public void SetFavorite(string key, bool on)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            var exists = _data.Favorites.FindIndex(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
            if (on)
            {
                if (exists < 0)
                {
                    _data.Favorites.Add(key);
                }
            }
            else
            {
                if (exists >= 0) _data.Favorites.RemoveAt(exists);
            }
            Save();
        }

        public IReadOnlyList<string> GetFavorites() => _data.Favorites;

        /// <summary>Source url the user last picked for a channel; null when nothing was remembered.</summary>
        public string? GetPreferredSource(string channelKey)
        {
            if (string.IsNullOrWhiteSpace(channelKey)) return null;
            return _data.PreferredSources.TryGetValue(channelKey, out var url) ? url : null;
        }

        /// <summary>Remembers the source url the user picked for a channel. Persists only on change.</summary>
        public void SetPreferredSource(string channelKey, string sourceUrl)
        {
            if (string.IsNullOrWhiteSpace(channelKey) || string.IsNullOrWhiteSpace(sourceUrl)) return;
            if (_data.PreferredSources.TryGetValue(channelKey, out var existing) &&
                string.Equals(existing, sourceUrl, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            _data.PreferredSources[channelKey] = sourceUrl;
            Save();
        }

        /// <summary>Aspect ratio the user last picked for a channel; null when the channel has none.</summary>
        public string? GetAspectRatio(string channelKey)
        {
            if (string.IsNullOrWhiteSpace(channelKey)) return null;
            return _data.AspectRatios.TryGetValue(channelKey, out var ratio) && !string.IsNullOrWhiteSpace(ratio)
                ? ratio
                : null;
        }

        /// <summary>
        /// Remembers the aspect ratio picked for a channel. "default" removes the entry, so the file only
        /// carries channels the user actually adjusted. Persists only when the stored value changes.
        /// </summary>
        public void SetAspectRatio(string channelKey, string ratio)
        {
            if (string.IsNullOrWhiteSpace(channelKey)) return;
            var value = string.IsNullOrWhiteSpace(ratio) ? "default" : ratio.Trim();
            if (value.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                if (_data.AspectRatios.Remove(channelKey)) Save();
                return;
            }
            if (_data.AspectRatios.TryGetValue(channelKey, out var existing) &&
                string.Equals(existing, value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            _data.AspectRatios[channelKey] = value;
            Save();
        }

        /// <summary>
        /// Ratio the user picked most recently, regardless of channel. It is the fallback for channels
        /// that have no memory of their own, so "set fill once and keep it after a restart" works even
        /// when the channel key changes (issue #55). Null means nothing was picked yet.
        /// </summary>
        public string? GetGlobalAspectRatio()
        {
            return string.IsNullOrWhiteSpace(_data.GlobalAspectRatio) ? null : _data.GlobalAspectRatio;
        }

        /// <summary>Remembers the last picked ratio as the global fallback. "default" clears it.</summary>
        public void SetGlobalAspectRatio(string ratio)
        {
            var value = string.IsNullOrWhiteSpace(ratio) ? "default" : ratio.Trim();
            if (value.Equals("default", StringComparison.OrdinalIgnoreCase)) value = "";
            if (string.Equals(_data.GlobalAspectRatio, value, StringComparison.OrdinalIgnoreCase)) return;
            _data.GlobalAspectRatio = value;
            Save();
        }

        /// <summary>Returns the opt-in playback evidence node, creating it on first use.</summary>
        public PlaybackHealthMemoryData GetOrCreatePlaybackHealthMemory()
            => _data.PlaybackHealth ??= new PlaybackHealthMemoryData();

        /// <summary>Read-only access to the playback evidence node; null while the opt-in switch never recorded.</summary>
        public PlaybackHealthMemoryData? PeekPlaybackHealthMemory() => _data.PlaybackHealth;

        /// <summary>Flushes playback evidence through the normal atomic user-data save.</summary>
        public void SavePlaybackHealthMemory() => Save();

        /// <summary>Returns the opt-in probe tier memory node, creating it on first use.</summary>
        public PlaybackProbeMemoryData GetOrCreatePlaybackProbeMemory()
            => _data.PlaybackProbeMemory ??= new PlaybackProbeMemoryData();

        /// <summary>Read-only access to the probe tier memory node; null while the switch never recorded.</summary>
        public PlaybackProbeMemoryData? PeekPlaybackProbeMemory() => _data.PlaybackProbeMemory;

        /// <summary>Flushes probe tier memory through the normal atomic user-data save.</summary>
        public void SavePlaybackProbeMemory() => Save();

        /// <summary>Returns the opt-in archive window memory node, creating it on first use.</summary>
        public ArchiveWindowMemoryData GetOrCreateArchiveWindowMemory()
            => _data.ArchiveWindowMemory ??= new ArchiveWindowMemoryData();

        /// <summary>Read-only access to archive window memory; null while the switch never recorded.</summary>
        public ArchiveWindowMemoryData? PeekArchiveWindowMemory() => _data.ArchiveWindowMemory;

        /// <summary>Flushes archive window memory through the normal atomic user-data save.</summary>
        public void SaveArchiveWindowMemory() => Save();

        public IReadOnlyList<HistoryItem> GetHistory() => _data.History.OrderByDescending(h => h.LastPlayedAtUtc).ToList();

        public void AddOrUpdateHistory(HistoryItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Key)) return;
            // Remove existing with same key AND same play type (允许同一频道的直播/回放/时移并存)
            _data.History.RemoveAll(h =>
                string.Equals(h.Key, item.Key, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(h.PlayType ?? "", item.PlayType ?? "", StringComparison.OrdinalIgnoreCase));
            item.LastPlayedAtUtc = DateTime.UtcNow;
            _data.History.Insert(0, item);
            // Trim
            if (_data.History.Count > HistoryLimit) _data.History.RemoveRange(HistoryLimit, _data.History.Count - HistoryLimit);
            Save();
        }

        public void RemoveHistory(string key)
        {
            _data.History.RemoveAll(h => string.Equals(h.Key, key, StringComparison.OrdinalIgnoreCase));
            Save();
        }

        public void ClearHistory()
        {
            _data.History.Clear();
            Save();
        }
    }

    public class UserData
    {
        public int Version { get; set; } = 1;
        public List<string> Favorites { get; set; } = new List<string>();
        public List<HistoryItem> History { get; set; } = new List<HistoryItem>();
        /// <summary>Per-channel memory of the source variant the user picked (channel key → source url).</summary>
        public Dictionary<string, string> PreferredSources { get; set; } = new Dictionary<string, string>();
        /// <summary>Per-channel memory of the picture aspect ratio (channel key → ratio).</summary>
        public Dictionary<string, string> AspectRatios { get; set; } = new Dictionary<string, string>();
        /// <summary>Last ratio the user picked anywhere; the fallback for channels without their own entry.</summary>
        public string GlobalAspectRatio { get; set; } = "";
        /// <summary>Opt-in CAP-HEALTH playback evidence (PlaybackHealthMemory); absent until the switch records data.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PlaybackHealthMemoryData? PlaybackHealth { get; set; }
        /// <summary>Opt-in CAP-PROBE per-source stable tier memory; absent until the switch records data.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PlaybackProbeMemoryData? PlaybackProbeMemory { get; set; }
        /// <summary>Opt-in per-channel/source archive window learning; absent until the switch records data.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ArchiveWindowMemoryData? ArchiveWindowMemory { get; set; }
        /// <summary>Unknown top-level keys are preserved verbatim for forward/backward compatibility.</summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? UnknownFields { get; set; }
    }

    public class HistoryItem
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Logo { get; set; } = "";
        public string Group { get; set; } = "";
        public string SourceUrl { get; set; } = "";
        public string PlayType { get; set; } = "live"; // live|catchup|timeshift
        public double PositionSec { get; set; } // optional
        public double DurationSec { get; set; } // optional
        public DateTime LastPlayedAtUtc { get; set; } = DateTime.UtcNow;
        public string PlayTypeLabel
        {
            get
            {
                var t = (PlayType ?? "").ToLowerInvariant();
                if (t == "catchup") return "回放";
                if (t == "timeshift") return "时移";
                return "直播";
            }
        }
    }
}
