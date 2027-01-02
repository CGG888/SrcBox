using System;
using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public readonly record struct ArchiveSourceChoice(Channel Channel, Source? Source, string CatchupTemplate, bool UsedSibling);

    /// <summary>
    /// Opt-in T-06 source follow: when the current channel entry carries no catchup-source but
    /// another entry with the same channel name does (typically an RTSP unicast variant in the
    /// same playlist), archive playback uses that variant's template and source while live
    /// playback keeps the originally selected source untouched.
    /// </summary>
    public static class ArchiveSourceSelector
    {
        static Source? FirstUsableSource(Channel? channel)
        {
            if (channel == null) return null;
            if (channel.Tag != null && !string.IsNullOrWhiteSpace(channel.Tag.Url)) return channel.Tag;
            return channel.Sources?.FirstOrDefault(s => s != null && !string.IsNullOrWhiteSpace(s.Url));
        }

        public static ArchiveSourceChoice? Select(Channel? current, IEnumerable<Channel>? allChannels)
        {
            if (current == null) return null;

            // Per-source metadata: the live source's own catchup-source is authoritative and no
            // sibling/channel-level template may be borrowed for it.
            var activeSource = FirstUsableSource(current);
            if (activeSource != null && !string.IsNullOrWhiteSpace(activeSource.CatchupSource))
            {
                if (activeSource.CatchupSupported == false)
                {
                    Logger.Debug($"[Source] 归档源选择跳过 channel={current.Name} source={activeSource.Name} reason=source_unsupported");
                    return null;
                }
                Logger.Debug($"[Source] 归档源选择命中 channel={current.Name} source={activeSource.Name} sibling=false template=source-catchup-source");
                return new ArchiveSourceChoice(current, activeSource, activeSource.CatchupSource, false);
            }
            if (ArchiveUrlBuilder.HasPerSourceCatchupMetadata(current))
            {
                Logger.Debug($"[Source] 归档源选择跳过 channel={current.Name} reason=per_source_metadata_without_selected_template");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(current.CatchupSource))
            {
                var currentSource = FirstUsableSource(current);
                Logger.Debug($"[Source] 归档源选择命中 channel={current.Name} source={currentSource?.Name ?? ""} sibling=false template=channel-catchup-source");
                return new ArchiveSourceChoice(current, currentSource, current.CatchupSource, false);
            }

            if (allChannels == null || string.IsNullOrWhiteSpace(current.Name))
            {
                Logger.Debug($"[Source] 归档源选择跳过 channel={current.Name} reason={(allChannels == null ? "no_channel_list" : "empty_name")}");
                return null;
            }
            var name = current.Name.Trim();
            var candidates = allChannels
                .Where(c => c != null
                    && !ReferenceEquals(c, current)
                    && string.Equals((c.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(c.CatchupSource)
                    && c.CatchupSupported != false
                    && FirstUsableSource(c) != null)
                .ToList();
            if (candidates.Count == 0)
            {
                Logger.Debug($"[Source] 归档源选择未命中 channel={name} reason=no_sibling_with_catchup");
                return null;
            }

            // Prefer the same tvg-id, then the same group, then playlist order.
            var chosen = candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(current.TvgId)
                    && string.Equals((c.TvgId ?? "").Trim(), current.TvgId.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(current.Group)
                    && string.Equals((c.Group ?? "").Trim(), current.Group.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? candidates[0];

            var source = FirstUsableSource(chosen);
            var tvgIdMatch = !string.IsNullOrWhiteSpace(current.TvgId)
                && string.Equals((chosen.TvgId ?? "").Trim(), current.TvgId.Trim(), StringComparison.OrdinalIgnoreCase);
            var groupMatch = !string.IsNullOrWhiteSpace(current.Group)
                && string.Equals((chosen.Group ?? "").Trim(), current.Group.Trim(), StringComparison.OrdinalIgnoreCase);
            Logger.Debug($"[Source] 归档源选择命中同名源 channel={name} sibling={chosen.Name} candidates={candidates.Count} source={source?.Name ?? ""} tvgIdMatch={tvgIdMatch} groupMatch={groupMatch} template=catchup-source");
            return new ArchiveSourceChoice(chosen, source, chosen.CatchupSource, true);
        }

        /// <summary>
        /// Builds a lightweight channel view for ArchiveUrlBuilder: archive template and source come
        /// from the chosen entry while the requested channel's name stays for logging/history.
        /// The live channel object itself is never mutated.
        /// </summary>
        public static Channel BuildArchiveView(Channel current, ArchiveSourceChoice choice)
        {
            if (!choice.UsedSibling) return current;
            var sibling = choice.Channel;
            Logger.Debug($"[Source] 归档源视图使用同名源 channel={current.Name} sibling={sibling.Name} template=catchup-source");
            return new Channel
            {
                Id = string.IsNullOrWhiteSpace(sibling.Id) ? current.Id : sibling.Id,
                Name = current.Name,
                TvgId = string.IsNullOrWhiteSpace(sibling.TvgId) ? current.TvgId : sibling.TvgId,
                TvgName = string.IsNullOrWhiteSpace(sibling.TvgName) ? current.TvgName : sibling.TvgName,
                Group = current.Group,
                Catchup = sibling.Catchup,
                CatchupSource = choice.CatchupTemplate,
                Tag = choice.Source
            };
        }
    }
}
