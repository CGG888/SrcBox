using System;
using System.Collections.Generic;
using System.Globalization;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Reads and selects the subtitle tracks embedded in the current stream. mpv publishes the track list
    /// as a node array, but its property layer also resolves the indexed form ("track-list/2/lang"), so
    /// this stays free of mpv_node marshalling and works through the existing IPlayerEngine surface.
    /// </summary>
    public static class SubtitleTrackService
    {
        /// <summary>Upper bound, so a broken property source cannot spin forever.</summary>
        public const int MaxTracks = 64;

        public static List<SubtitleTrackInfo> Read(IPlayerEngine? engine)
        {
            var tracks = new List<SubtitleTrackInfo>();
            if (engine == null)
            {
                Diagnostics.Logger.Debug("[Subtitle] 读取字幕轨列表跳过 reason=engine_missing");
                return tracks;
            }

            long count;
            try { count = engine.GetPropertyLong("track-list/count") ?? 0; }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Subtitle] 读取字幕轨数量失败 error={ex.GetType().Name}: {ex.Message}");
                return tracks;
            }

            for (var i = 0L; i < count && i < MaxTracks; i++)
            {
                try
                {
                    if (!string.Equals(engine.GetPropertyString($"track-list/{i}/type"), "sub", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var id = engine.GetPropertyLong($"track-list/{i}/id");
                    if (id == null) continue;

                    tracks.Add(new SubtitleTrackInfo(
                        (int)id.Value,
                        engine.GetPropertyString($"track-list/{i}/title"),
                        engine.GetPropertyString($"track-list/{i}/lang"),
                        engine.GetPropertyString($"track-list/{i}/codec"),
                        engine.GetPropertyBool($"track-list/{i}/selected") ?? false,
                        engine.GetPropertyBool($"track-list/{i}/external") ?? false));
                }
                catch (Exception ex)
                {
                    Diagnostics.Logger.Debug($"[Subtitle] 读取字幕轨失败 index={i} error={ex.GetType().Name}: {ex.Message}");
                }
            }

            Diagnostics.Logger.Debug($"[Subtitle] 字幕轨列表读取完成 count={tracks.Count} selected={tracks.Count(t => t.Selected)} external={tracks.Count(t => t.External)}");
            return tracks;
        }

        /// <summary>Selects an embedded subtitle track; a null id turns subtitles off ("no").</summary>
        public static void Select(IPlayerEngine? engine, int? trackId)
        {
            if (engine == null)
            {
                Diagnostics.Logger.Debug($"[Subtitle] 切换字幕轨跳过 reason=engine_missing trackId={trackId?.ToString() ?? "off"}");
                return;
            }
            try
            {
                engine.SetPropertyString("sid", trackId.HasValue
                    ? trackId.Value.ToString(CultureInfo.InvariantCulture)
                    : "no");
                Diagnostics.Logger.Debug($"[Subtitle] 字幕轨切换请求已发送 trackId={trackId?.ToString() ?? "off"}");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Subtitle] 切换字幕轨失败 trackId={trackId?.ToString() ?? "off"} error={ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>Menu label for a track: title, language and codec, skipping the empty parts.</summary>
        public static string Describe(SubtitleTrackInfo? track)
        {
            if (track == null) return "";

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(track.Title)) parts.Add(track.Title.Trim());
            if (!string.IsNullOrWhiteSpace(track.Language)) parts.Add(track.Language.Trim());
            if (!string.IsNullOrWhiteSpace(track.Codec)) parts.Add(track.Codec.Trim());
            if (parts.Count == 0) parts.Add("#" + track.Id.ToString(CultureInfo.InvariantCulture));

            return string.Join(" · ", parts);
        }
    }
}
