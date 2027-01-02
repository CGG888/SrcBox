using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow
{
    public sealed class MainWindowRecordingActionsViewModel : ViewModelBase
    {
        public bool ResolveRecordingEnabled(bool? appSettingsEnabled)
        {
            return appSettingsEnabled ?? true;
        }

        public string ResolveRecordingToolTip(bool recordingNow, Func<string, string, string> localizer)
        {
            return recordingNow 
                ? localizer("Overlay_RecordStop", "停止录播") 
                : localizer("Overlay_RecordNow", "实时录播");
        }

        public RecordingState BuildRecordingState(bool recordingNow, string filePath, DateTime? startUtc)
        {
            return new RecordingState(recordingNow, filePath, startUtc);
        }

        public string ResolveProgramTitle(
            Channel? currentChannel,
            EpgProgram? currentPlayingProgram,
            DateTime? programTime,
            Func<string?, string?, string?, List<EpgProgram>?> getPrograms)
        {
            if (currentPlayingProgram != null && !string.IsNullOrWhiteSpace(currentPlayingProgram.Title))
                return currentPlayingProgram.Title;

            try
            {
                var focusTime = programTime ?? DateTime.Now;
                if (currentChannel != null)
                {
                    var progs = getPrograms(currentChannel.TvgId, currentChannel.TvgName, currentChannel.Name);
                    var p = progs?.FirstOrDefault(x => x.Start <= focusTime && x.End > focusTime);
                    if (p != null && !string.IsNullOrWhiteSpace(p.Title)) return p.Title;
                }
            }
            catch { }
            return "";
        }

        public async Task<List<RecordingGroup>> LoadRecordingsLocalGroupedAsync(
            List<Channel> channels,
            EpgService epgService)
        {
            try
            {
                string Resolver(string channel, DateTime? start)
                {
                    try
                    {
                        var ch = channels?.FirstOrDefault(c => string.Equals(c.Name ?? "", channel ?? "", StringComparison.OrdinalIgnoreCase));
                        var progs = epgService?.GetPrograms(ch?.TvgId, ch?.TvgName, channel);
                        if (progs != null && start.HasValue)
                        {
                            var p = progs.FirstOrDefault(x => x.Start <= start.Value && x.End > start.Value);
                            if (p != null && !string.IsNullOrWhiteSpace(p.Title)) return p.Title;
                        }
                    }
                    catch { }
                    return "";
                }
                TimeSpan? DurationResolver(string channel, DateTime? start)
                {
                    try
                    {
                        var ch = channels?.FirstOrDefault(c => string.Equals(c.Name ?? "", channel ?? "", StringComparison.OrdinalIgnoreCase));
                        var progs = epgService?.GetPrograms(ch?.TvgId, ch?.TvgName, channel);
                        if (progs != null && start.HasValue)
                        {
                            var p = progs.FirstOrDefault(x => x.Start <= start.Value && x.End > start.Value);
                            if (p != null) return (p.End - start.Value);
                        }
                    }
                    catch { }
                    return null;
                }
                var svc = new RecordingIndexService();
                try { Logger.Debug($"[Recording] 开始加载本地录制分组 channels={channels?.Count ?? 0}"); } catch { }
                var groups = await svc.GetAllLocalGroupedAsync((ch, st) => Resolver(ch, st), (ch, st) => DurationResolver(ch, st));
                try { Logger.Debug($"[Recording] 本地录制分组加载完成 groups={groups?.Count ?? 0} entries={groups?.Sum(g => g.Items?.Count ?? 0) ?? 0}"); } catch { }
                return groups ?? new List<RecordingGroup>();
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 加载本地录制分组失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return new List<RecordingGroup>();
            }
        }

        public async Task<List<RecordingEntry>> MergeRemoteRecordingsAsync(
            List<RecordingGroup> groups,
            List<Channel> channels,
            EpgService epgService)
        {
            try
            {
                string Resolver(string channel, DateTime? start)
                {
                    try
                    {
                        var ch = channels?.FirstOrDefault(c => string.Equals(c.Name ?? "", channel ?? "", StringComparison.OrdinalIgnoreCase));
                        var progs = epgService?.GetPrograms(ch?.TvgId, ch?.TvgName, channel);
                        if (progs != null && start.HasValue)
                        {
                            var p = progs.FirstOrDefault(x => x.Start <= start.Value && x.End > start.Value);
                            if (p != null && !string.IsNullOrWhiteSpace(p.Title)) return p.Title;
                        }
                    }
                    catch { }
                    return "";
                }
                TimeSpan? DurationResolver(string channel, DateTime? start)
                {
                    try
                    {
                        var ch = channels?.FirstOrDefault(c => string.Equals(c.Name ?? "", channel ?? "", StringComparison.OrdinalIgnoreCase));
                        var progs = epgService?.GetPrograms(ch?.TvgId, ch?.TvgName, channel);
                        if (progs != null && start.HasValue)
                        {
                            var p = progs.FirstOrDefault(x => x.Start <= start.Value && x.End > start.Value);
                            if (p != null) return (p.End - start.Value);
                        }
                    }
                    catch { }
                    return null;
                }

                var svc = new RecordingIndexService();
                var channelNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in groups) { if (!string.IsNullOrWhiteSpace(g.Channel)) channelNames.Add(g.Channel); }
                if (channels != null) foreach (var c in channels) { if (!string.IsNullOrWhiteSpace(c.Name)) channelNames.Add(c.Name!); }
                try { Logger.Debug($"[Recording] 开始合并远程录制 groups={groups.Count} channelCandidates={channelNames.Count}"); } catch { }

                foreach (var ch in channelNames)
                {
                    try
                    {
                        var flat = await svc.GetForChannelAsync(ch, (st) => 
                        { 
                            try 
                            { 
                                var title = Resolver(ch, st); 
                                var dur = DurationResolver(ch, st); 
                                return (string.IsNullOrWhiteSpace(title) ? null : title, dur); 
                            } 
                            catch { return (null, null); } 
                        });
                        if (flat != null && flat.Count > 0)
                        {
                            var existing = groups.FirstOrDefault(x => string.Equals(x.Channel ?? "", ch ?? "", StringComparison.OrdinalIgnoreCase));
                            if (existing == null)
                            {
                                existing = new RecordingGroup { Channel = ch };
                                groups.Add(existing);
                            }
                            existing.Items = flat.OrderByDescending(x => x.StartTime ?? DateTime.MinValue).ToList();
                        }
                    }
                    catch (Exception ex)
                    {
                        try { Logger.Warn($"[Recording] 合并频道远程录制失败 channel={ch} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 合并远程录制失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            
            var mergedEntries = groups.SelectMany(g => g.Items ?? new List<RecordingEntry>()).ToList();
            try { Logger.Debug($"[Recording] 远程录制合并完成 groups={groups.Count} entries={mergedEntries.Count}"); } catch { }
            return mergedEntries;
        }

        public async Task UpdateChannelRecordingsAsync(
            List<RecordingGroup> allGroups,
            string channelKey,
            List<Channel> channels,
            EpgService epgService)
        {
            try
            {
                var svc = new RecordingIndexService();
                (string? title, TimeSpan?) Resolver(DateTime? start)
                {
                    try
                    {
                        var ch = channelKey ?? "";
                        var matchedChannel = channels?.FirstOrDefault(c => string.Equals(c.Name ?? "", ch ?? "", StringComparison.OrdinalIgnoreCase));
                        var progs = epgService?.GetPrograms(matchedChannel?.TvgId, matchedChannel?.TvgName, ch);
                        if (progs != null && start.HasValue)
                        {
                            var p = progs.FirstOrDefault(x => x.Start <= start.Value && x.End > start.Value);
                            if (p != null) return (p.Title, (p.End - start.Value));
                        }
                    }
                    catch { }
                    return (null, null);
                }
                var list = await svc.GetForChannelAsync(channelKey ?? "", Resolver) ?? new List<RecordingEntry>();
                
                var grp = allGroups.FirstOrDefault(g => string.Equals(g.Channel ?? "", channelKey ?? "", StringComparison.OrdinalIgnoreCase));
                if (grp == null)
                {
                    grp = new RecordingGroup { Channel = channelKey ?? "" };
                    allGroups.Add(grp);
                }
                grp.Items = list.OrderByDescending(x => x.StartTime ?? DateTime.MinValue).ThenByDescending(x => x.SizeBytes).ToList();
                try { Logger.Debug($"[Recording] 频道录制列表已更新 channel={channelKey} count={list.Count} totalGroups={allGroups.Count}"); } catch { }
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 更新频道录制列表失败 channel={channelKey} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        public RecordingFilterResult ApplyFilter(
            List<RecordingGroup> allGroups,
            string searchText,
            Func<string, string, string> countLocalizer)
        {
            try
            {
                var q = (searchText ?? "").Trim();
                bool hasQ = !string.IsNullOrWhiteSpace(q);
                Func<string, bool> match = s => string.IsNullOrWhiteSpace(q) ? true :
                    (s?.IndexOf(q, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0;
                
                var filteredGroups = new List<RecordingGroup>();
                int total = 0;
                foreach (var g in allGroups)
                {
                    var items = hasQ ? g.Items.Where(it => match(it.Title) || match(it.PathOrUrl)).ToList() : g.Items.ToList();
                    if (items.Count > 0 || !hasQ)
                    {
                        filteredGroups.Add(new RecordingGroup { Channel = g.Channel, Items = items });
                        total += items.Count;
                    }
                }
                
                var countText = countLocalizer("Drawer_Records_Count", "共") + $" {total} " + countLocalizer("Drawer_Records_Unit", "个录播");
                try { Logger.Debug($"[Recording] 录制列表筛选 search='{q}' groups={filteredGroups.Count} total={total}"); } catch { }
                return new RecordingFilterResult(filteredGroups, countText);
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 录制列表筛选失败 search='{searchText ?? ""}' error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return new RecordingFilterResult(new List<RecordingGroup>(), "");
            }
        }
    }

    public sealed class RecordingFilterResult
    {
        public List<RecordingGroup> Groups { get; }
        public string CountText { get; }

        public RecordingFilterResult(List<RecordingGroup> groups, string countText)
        {
            Groups = groups;
            CountText = countText;
        }
    }

    public sealed class RecordingState
    {
        public bool IsRecording { get; }
        public string FilePath { get; }
        public DateTime? StartUtc { get; }

        public RecordingState(bool isRecording, string filePath, DateTime? startUtc)
        {
            IsRecording = isRecording;
            FilePath = filePath;
            StartUtc = startUtc;
        }
    }
}
