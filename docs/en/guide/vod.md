# VOD Sources

VOD Sources is SrcBox's aggregated on-demand module: it brings your self-configured legal VOD sites into one panel for search, categories, rankings, details and playback, sharing watch history, resume position and skip-intro/outro settings between the desktop player and the web player.

::: warning Prerequisites
VOD is **off by default** and requires accepting the usage notice. SrcBox does not bundle, provide or recommend any VOD site; every site is configured by you and you are responsible for using legal sources.
:::

## Purpose

- **Unified search** across enabled sites, merging and deduplicating by title with year/region/genre filters and pagination.
- **Discovery** via latest releases, categories and Douban rankings (Top 250, popular series, etc.).
- **Details & source selection**: posters, overview, cast, multiple sources, numbered lines and episodes.
- **Playback & resume**: built-in mpv playback or browser playback, with per-title episode and second resume that survives switching sources or lines.
- **Enhancements**: source latency/speed tests, HLS quality levels, skip intro/outro, auto-next, history and favorites.

## Enable and configure

1. Open **Settings → VOD**, read and accept the notice, then enable VOD.
2. Add legal sites you obtained yourself (AppleCMS JSON/XML APIs) and set primary site, enabled state and order.
3. Adjust options as needed: page size (default 20, shared by desktop and web), per-site timeout, sort order, primary-only, automatic source fallback, default play mode, VOD playback proxy (HTTP only), adult content filter and Douban data/image proxy.
4. Save, then open the VOD drawer or the web remote VOD page.

::: tip Page size
"Results per page" is the shared page size for desktop lists, web lists and rankings; changes apply to both ends immediately.
:::

## Search and browsing

- **Search** fans out to enabled sites in parallel, returns faster sites first and fills slow sites in later; repeated searches reuse cache and in-flight requests.
- **Filters**: year, region and genre combinations; the web page offers previous/next/jump controls.
- **Home & categories**: latest releases and categories merged across sites, deduplicated and paginated.
- **Rankings**: Douban lists are discovery-only; search again to find a playable source.
- **Cache**: in-memory lists/searches plus on-disk snapshots for home/categories/search so restarts show stale results and refresh in the background.

## Detail page

| Area | Description |
|---|---|
| Poster & info | Poster, title, year, type, region, remarks and overview; missing posters fall back to other sources |
| Sources | Different sites for the same title; switch sources, test one or all |
| Lines | Numbered playback lines parsed from the source playlist |
| Episodes | Episodes of the selected line, wrapping/scrolling for long series |
| Speed test | Active source probes the real playback path (m3u8 + first segment TTFB/throughput); other sources probe API latency/speed |
| Actions | Play, open in browser, refresh detail, favorite |

## Playback modes

### Built-in player

With "Built-in player" selected on desktop, mpv plays the resolved media URL directly and supports H.264/H.265, common containers, audio tracks and subtitles — best for high bitrates and formats browsers cannot play.

- Failed starts try other lines/sources automatically.
- Progress is saved during playback and on exit/switch.
- Supports speed control, skip intro/outro and auto-next.

### Browser playback

- **Web remote**: browser playback opens the SrcBox web player with source/line/episode pickers, previous/next, quality levels, skip intro/outro and progress sync.
- **Desktop**: the default "site player page" mode opens the site page in the system browser without resolving media URLs; media resolution only runs when you choose the built-in or web player.

### Web player

- Tries the resolved source URL directly; HTTPS pages with HTTP sources or direct failures/CORS/hotlink blocks fall back to the local proxy automatically.
- Supports HLS (bundled hls.js), FLV/MPEG-TS (bundled mpegts.js) and native MP4/WebM.
- Reports progress every ~5–8 seconds and on pause/seek/hide/unload, staying in sync with desktop history.
- Shows the current episode number and name in the page header and tab title.

## History and resume

- History is stored per normalized title with source, line, episode, seconds and poster.
- Desktop and web share the same history; open history pages refresh after either side updates it.
- Resume matches by **episode**, so switching line or source keeps the same episode position.
- History supports continue playback and removing a single entry.

## Skip intro / outro

- Per-series intro end and outro start (0–600 seconds, intro must be before outro), with an on/off switch.
- Set from the desktop "Playback speed" menu or the web player's "Skip intro/outro" panel; both share the same settings.
- Playback skips the intro automatically and advances to the next episode at the outro; 0 disables a marker.

## Notes

- **Codec/format limits**: browsers cannot decode H.265/HEVC, AC-3/DTS or DRM/SAMPLE-AES streams; switch line/source or use the desktop player.
- **Network/hotlinking**: some sites need specific Referer/UA or cookies; the web player retries via the local proxy, and remaining failures are usually upstream.
- **Player tokens**: web player tokens last about 6 hours; after saving settings or restarting the service, reopen playback from SrcBox if a page reports an expired session.
- **Proxy**: the VOD playback proxy supports HTTP proxies only (no SOCKS).
- **Safety**: adult content filtering hides restricted items from lists, details and playback; do not configure unknown or infringing sites.

## Troubleshooting

| Symptom | What to check |
|---|---|
| No search results | VOD enabled, site enabled and API reachable; turn off primary-only or change keyword/filters |
| Missing poster | Provided by site CDN; switch source or retry; missing posters try other sources |
| Built-in playback fails | Check logs for resolved URL and HTTP status; switch line/source or disable the VOD proxy |
| Web player keeps loading | Refresh and check static assets; read the status bar; confirm the stream format is supported |
| Browser fails but desktop plays | Usually codec/format limits or hotlinking; switch line or use the desktop player |
| History time differs | Ensure the player page has not expired; refresh history; the newest report wins when both ends play the same title |
