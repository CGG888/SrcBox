using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.IO.Compression;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Services
{
    public class M3UParser
    {
        private HttpClient _http => HttpClientService.Instance.Client;
        public string TvgUrl { get; set; } = "";
        
        public M3UParser()
        {
        }
        public async Task<List<Channel>> ParseFromUrlAsync(string url)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                LibmpvIptvClient.Diagnostics.Logger.Info("[Playlist] 开始下载播放列表");
                // Bounded download (64 MB default): an oversized or hostile playlist used to be buffered in
                // full and could take the process down.
                var data = await _http.GetByteArrayAsyncWithRetry(url);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 播放列表下载完成 bytes={data.Length} elapsed={sw.ElapsedMilliseconds}ms");
                
                string text;
                if (IsGzip(data))
                {
                    using var ms = new MemoryStream(data);
                    using var gz = new GZipStream(ms, CompressionMode.Decompress);
                    // Bound the decompressed size as well: the compressed payload can be tiny and expand far
                    // beyond the download limit (gzip bomb).
                    text = await ReadBoundedTextAsync(gz);
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 播放列表已解压 bytes={data.Length} elapsed={sw.ElapsedMilliseconds}ms");
                }
                else
                {
                    text = DetectAndDecodeText(data);
                }
                return Parse(text, new Uri(url));
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Playlist] 播放列表加载失败 url={url} stage=download-or-parse error={ex.GetType().Name} message={ex.Message}");
                throw; // Rethrow to let caller handle
            }
        }
        /// <summary>Decodes an already bounded response using the playlist's normal gzip/charset rules.</summary>
        internal static async Task<string> DecodePlaylistAsync(byte[] data, int maxDecompressedBytes = int.MaxValue)
        {
            if (IsGzip(data))
            {
                using var ms = new MemoryStream(data);
                using var gz = new GZipStream(ms, CompressionMode.Decompress);
                return await ReadBoundedTextAsync(gz, maxDecompressedBytes);
            }
            return DetectAndDecodeText(data);
        }

        /// <summary>Reads text from a stream while refusing to buffer more than the download limit.</summary>
        static async Task<string> ReadBoundedTextAsync(Stream stream, long maxBytes = HttpClientExtensions.MaxDownloadBytes)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    throw new InvalidOperationException($"解压后的播放列表超过上限 {maxBytes} 字节");
                }
                buffer.Write(chunk, 0, read);
            }
            return DetectAndDecodeText(buffer.ToArray());
        }

        public async Task<List<Channel>> ParseFromPathAsync(string path)        {
            var sw = Stopwatch.StartNew();
            var bytes = await File.ReadAllBytesAsync(path);
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 本地播放列表读取完成 path={path} bytes={bytes.Length} elapsed={sw.ElapsedMilliseconds}ms");
            var text = DetectAndDecodeText(bytes);
            return Parse(text, null);
        }
        public List<Channel> Parse(string content, Uri? baseUri = null)
        {
            TvgUrl = "";
            if (string.IsNullOrEmpty(content))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[Playlist] 解析跳过 reason=empty-content");
                return new List<Channel>();
            }
            var sw = Stopwatch.StartNew();
            content = content.TrimStart('\uFEFF', '\u200B');
            var lines = content.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var channels = new List<Channel>();
            if (lines.Length == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[Playlist] 解析跳过 reason=no-lines");
                return channels;
            }
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 解析开始 lines={lines.Length} contentLength={content.Length}");
            // 容忍前面有备注行，查找第一行 #EXTM3U
            int startIdx = 0;
            while (startIdx < lines.Length && !lines[startIdx].TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
                startIdx++;
            
            // 如果没找到 #EXTM3U，尝试查找第一个 #EXTINF
            if (startIdx >= lines.Length)
            {
                startIdx = -1;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].TrimStart().StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
                    {
                        startIdx = i - 1;
                        break;
                    }
                }
                // 如果也没找到 #EXTINF，则无法解析（因为我们需要 EXTINF 元数据）
                if (startIdx == -1)
                {
                    var fallback = ParseAsTxtFallback(content);
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 解析完成 format=txt-fallback lines={lines.Length} channels={fallback.Count} skipped=0 txtFallback=true elapsed={sw.ElapsedMilliseconds}ms");
                    return fallback;
                }
            }
            
            // 解析头部属性
            if (startIdx >= 0 && lines[startIdx].StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
            {
                var header = lines[startIdx];
                var headerAttrs = ParseAttributes(header.AsSpan().Slice("#EXTM3U".Length));
                if (headerAttrs.TryGetValue("x-tvg-url", out var tvg)) TvgUrl = tvg;
                else if (headerAttrs.TryGetValue("url-tvg", out var utvg)) TvgUrl = utvg;
            }

            string? currentInf = null;
            string currentGroup = "";
            int skipped = 0;
            for (int i = startIdx + 1; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.StartsWith("#EXTGRP", StringComparison.OrdinalIgnoreCase))
                {
                    var group = line.Substring("#EXTGRP".Length).TrimStart(':', ' ').Trim();
                    if (group.Length > 0) currentGroup = group;
                }
                else if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
                {
                    if (currentInf != null) skipped++;
                    currentInf = line;
                }
                else if (!line.StartsWith("#"))
                {
                    if (currentInf != null)
                    {
                        var ch = BuildChannel(currentInf.AsSpan(), line, baseUri, currentGroup);
                        if (ch != null) channels.Add(ch);
                        else skipped++;
                    }
                    else skipped++;
                    currentInf = null;
                }
            }

            if (channels.Count == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] M3U解析未得到频道，尝试TXT回退 lines={lines.Length} skipped={skipped} elapsed={sw.ElapsedMilliseconds}ms");
                var fallback = ParseAsTxtFallback(content);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 解析完成 format=txt-fallback lines={lines.Length} channels={fallback.Count} skipped={skipped} txtFallback=true elapsed={sw.ElapsedMilliseconds}ms");
                return fallback;
            }

            LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 解析完成 format=m3u lines={lines.Length} channels={channels.Count} skipped={skipped} txtFallback=false elapsed={sw.ElapsedMilliseconds}ms");
            return channels;
        }

        /// <summary>
        /// Plain-text playlists ("名称,url" with "#genre#" groups) are common in China and are
        /// served from urls without a .txt suffix, so fall back to the txt parser.
        /// </summary>
        static List<Channel> ParseAsTxtFallback(string content)
        {
            try { return new TxtParser().Parse(content); }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] TXT回退解析异常 error={ex.GetType().Name} message={ex.Message}");
                return new List<Channel>();
            }
        }
        Channel? BuildChannel(ReadOnlySpan<char> extinf, string url, Uri? baseUri, string? fallbackGroup = null)
        {
            var attrs = ParseAttributes(extinf);
            var name = ParseDisplayName(extinf);
            var groupTitle = attrs.GetValueOrDefault("group-title") ?? "";
            if (string.IsNullOrWhiteSpace(groupTitle) && !string.IsNullOrWhiteSpace(fallbackGroup))
                groupTitle = fallbackGroup!;
            var logoValue = attrs.GetValueOrDefault("tvg-logo") ?? attrs.GetValueOrDefault("logo") ?? "";
            var ch = ChannelPool.Rent();
            ch.Id = attrs.TryGetValue("tvg-id", out var tid) ? tid : "";
            ch.Name = name ?? "";
            ch.Group = string.Intern(groupTitle);
            ch.Logo = string.Intern(logoValue);
            ch.TvgId = attrs.TryGetValue("tvg-id", out var tid2) ? tid2 : "";
            ch.TvgName = attrs.GetValueOrDefault("tvg-name") ?? "";
            ch.Catchup = attrs.GetValueOrDefault("catchup") ?? "";
            ch.CatchupSource = attrs.GetValueOrDefault("catchup-source") ?? "";
            ch.CatchupSupported = ParseCatchupSupported(
                attrs.GetValueOrDefault("catchup_supported") ?? attrs.GetValueOrDefault("catchup-supported"));

            // Fallback: If logo is empty, try to extract from #EXTINF: -1 logo="http://..."
            if (string.IsNullOrEmpty(ch.Logo))
            {
                var logoMatch = Regex.Match(extinf.ToString(), @"logo=[""']([^""']+)[""']");
                if (logoMatch.Success)
                {
                    ch.Logo = logoMatch.Groups[1].Value;
                }
            }
            if (string.IsNullOrWhiteSpace(ch.Id))
            {
                var key = (ch.Name + "|" + ch.Group).ToLowerInvariant();
                ch.Id = Convert.ToHexString(Encoding.UTF8.GetBytes(key));
            }
            var srcQual = new SourceQuality();
            string suffix = "";
            try
            {
                // 1. Check URL Suffix
                var idxDollarRaw = url.LastIndexOf('$');
                if (idxDollarRaw >= 0 && idxDollarRaw < url.Length - 1)
                {
                    suffix = url.Substring(idxDollarRaw + 1);
                }

                // 2. Combine Name + Suffix for keyword matching
                var searchTarget = (ch.Name + " " + suffix).ToUpperInvariant();

                // Resolution
                if (searchTarget.Contains("UHD") || searchTarget.Contains("4K") || searchTarget.Contains("超高清") || searchTarget.Contains("2160P"))
                    srcQual.Height = 2160;
                else if (searchTarget.Contains("FHD") || searchTarget.Contains("1080P") || searchTarget.Contains("1080I") || searchTarget.Contains("全高清"))
                    srcQual.Height = 1080;
                else if (searchTarget.Contains("HD") || searchTarget.Contains("720P") || searchTarget.Contains("高清"))
                    srcQual.Height = 720;
                else if (searchTarget.Contains("SD") || searchTarget.Contains("576P") || searchTarget.Contains("480P") || searchTarget.Contains("标清"))
                    srcQual.Height = 576;

                // FPS (Usually only in suffix or name like "50fps")
                var mFps = Regex.Match(searchTarget, @"([0-9]+(\.[0-9]+)?)\s*FPS", RegexOptions.IgnoreCase);
                if (mFps.Success)
                {
                    if (double.TryParse(mFps.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var f)) srcQual.Fps = f;
                }

                // Codec
                if (searchTarget.Contains("HEVC") || searchTarget.Contains("H.265"))
                    srcQual.Codec = "HEVC";
                else if (searchTarget.Contains("AVC") || searchTarget.Contains("H.264"))
                    srcQual.Codec = "H.264";
            }
            catch { }
            var cleaned = NormalizeUrl(url, baseUri);
            var u = ResolveUrl(cleaned, baseUri);
            var src = new Source
            {
                Id = Convert.ToHexString(Encoding.UTF8.GetBytes(ch.Id + "|" + u)),
                Name = suffix,
                ChannelId = ch.Id,
                Url = u,
                Protocol = GuessProtocol(u),
                Transport = TransportHint.Auto,
                Quality = srcQual,
                Catchup = ch.Catchup,
                CatchupSource = ch.CatchupSource,
                CatchupSupported = ch.CatchupSupported
            };
            ch.Tag = src;
            ch.Sources.Add(src);

            return ch;
        }
        static bool IsGzip(byte[] data) => data.Length > 2 && data[0] == 0x1F && data[1] == 0x8B;
        static string DetectAndDecodeText(byte[] data)
        {
            // 1. Check for BOM
            if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(data);
            }

            // 2. Try Strict UTF-8
            try
            {
                // throwOnInvalidBytes: true
                var utf8Strict = new UTF8Encoding(false, true);
                return utf8Strict.GetString(data);
            }
            catch
            {
                // UTF-8 failed, try GBK
                try
                {
                    // Register CodePages for .NET Core compatibility
                    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                    var gb = Encoding.GetEncoding("GB18030");
                    return gb.GetString(data);
                }
                catch
                {
                    // Fallback to default (usually ANSI/GBK on Chinese Windows)
                    return Encoding.Default.GetString(data);
                }
            }
        }
        static string NormalizeUrl(string input, Uri? baseUri)
        {
            var s = input.Trim();
            var idxDollar = s.IndexOf('$');
            if (idxDollar > 0) s = s.Substring(0, idxDollar).Trim();

            if (s.EndsWith(",")) s = s.TrimEnd(',');

            if (s.StartsWith("http", StringComparison.OrdinalIgnoreCase) || 
                s.StartsWith("rtp", StringComparison.OrdinalIgnoreCase) || 
                s.StartsWith("udp", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase))
            {
                return s;
            }

            if (IsValidAbsoluteUrl(s)) return s;

            var idxSpace = s.IndexOf(' ');
            if (idxSpace > 0)
            {
                 var t = s.Substring(0, idxSpace).Trim();
                 if (IsValidAbsoluteUrl(t)) return t;
            }

            return s;
        }
        static bool IsValidAbsoluteUrl(string s)
        {
            return Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps || u.Scheme == "rtsp" || u.Scheme == "rtp" || u.Scheme == "udp" || u.Scheme == "srt" || u.Scheme == "file");
        }
        static string ResolveUrl(string url, Uri? baseUri)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var abs)) return abs.AbsoluteUri;

            if (baseUri != null && Uri.TryCreate(baseUri, url, out var rel)) return rel.AbsoluteUri;

            return url;
        }
        static StreamProtocol GuessProtocol(string url)
        {
            var u = url.ToLowerInvariant();
            if (u.Contains(".m3u8") || u.StartsWith("hls+")) return StreamProtocol.HLS;
            if (u.Contains(".mpd") || u.StartsWith("dash+")) return StreamProtocol.DASH;
            if (u.StartsWith("rtsp://")) return StreamProtocol.RTSP;
            if (u.StartsWith("rtp://") || u.StartsWith("udp://")) return StreamProtocol.RTP;
            if (u.StartsWith("srt://")) return StreamProtocol.SRT;
            if (u.StartsWith("http://") || u.StartsWith("https://")) return StreamProtocol.HTTP;
            return StreamProtocol.FILE;
        }
        /// <summary>
        /// Conservative parser for the catchup_supported attribute. Only explicit false tokens
        /// disable catch-up; positive numeric values (for example 180/737) and true tokens mark
        /// it supported; absent or unrecognised values stay unknown so legacy behaviour is kept.
        /// </summary>
        internal static bool? ParseCatchupSupported(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var text = value!.Trim().ToLowerInvariant();
            if (text is "false" or "0" or "no" or "off" or "none" or "unsupported") return false;
            if (text is "true" or "yes" or "on" or "supported" or "1") return true;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                return number > 0 ? true : null;
            return null;
        }

        static Dictionary<string, string> ParseAttributes(ReadOnlySpan<char> input)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            int startIdx = 0;
            if (input.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                int colon = input.IndexOf(':');
                startIdx = colon > 0 ? colon + 1 : 7;
            }

            int i = startIdx;
            int len = input.Length;

            while (i < len)
            {
                while (i < len && char.IsWhiteSpace(input[i])) i++;
                if (i >= len) break;

                if (input[i] == ',')
                {
                    int nextEq = input.Slice(i).IndexOf('=');
                    if (nextEq < 0) break;
                    i++;
                    continue;
                }

                int keyStart = i;
                while (i < len && (char.IsLetterOrDigit(input[i]) || input[i] == '-' || input[i] == '_' || input[i] == '.'))
                {
                    i++;
                }

                var key = input.Slice(keyStart, i - keyStart).ToString();
                if (key.Length == 0) break;

                while (i < len && char.IsWhiteSpace(input[i])) i++;

                if (i >= len || input[i] != '=')
                {
                    if (int.TryParse(key, out _)) continue;
                    break;
                }

                i++;

                while (i < len && char.IsWhiteSpace(input[i])) i++;
                if (i >= len) break;

                string value;
                if (input[i] == '"')
                {
                    i++;
                    int valStart = i;
                    while (i < len && input[i] != '"') i++;
                    value = input.Slice(valStart, i - valStart).ToString();
                    if (i < len) i++;
                }
                else
                {
                    int valStart = i;
                    while (i < len && !char.IsWhiteSpace(input[i]) && input[i] != ',') i++;
                    value = input.Slice(valStart, i - valStart).ToString();
                }

                dict[key] = value;
            }

            return dict;
        }

        static string? ParseDisplayName(ReadOnlySpan<char> extinf)
        {
            var comma = extinf.LastIndexOf(',');
            if (comma < 0) return null;
            return extinf.Slice(comma + 1).Trim().ToString();
        }
    }
}
