# Roadmap

SrcBox is committed to continuously improving the IPTV viewing experience. This page reflects the current release, **v1.1.26**, and is updated as the product evolves. In-progress and future items may change as development proceeds.

## <span style="font-size:1.2em">✨</span> Completed

### Core Playback & Catchup

<span style="color:#22c55e">✔</span> **FCC Fast Channel Switching** - Millisecond-level channel switching, optimized for IPTV<br>
<span style="color:#22c55e">✔</span> **M3U Playlists** - Local/remote playlists, UTF-8/GB18030 encoding, and `#EXTINF` extended attributes<br>
<span style="color:#22c55e">✔</span> **M3U Binary Cache** - ETag/Last-Modified validation reduces repeat downloads and speeds up playlist loading<br>
<span style="color:#22c55e">✔</span> **EPG Electronic Program Guide** - Parses XMLTV (including `.gz`) with progressive loading across multiple sources, smart channel matching, and multiple guide sources<br>
<span style="color:#22c55e">✔</span> **EPG Timeline** - The bottom bar and fullscreen overlay show program blocks, broadcast progress, and Live/Catchup/Timeshift/Reminder statuses; hover for details, click a program or the ruler to jump, and click the live status chip to return to live<br>
<span style="color:#22c55e">✔</span> **Catchup Replay** - Template-based replay URLs with Kodi/APTV placeholders, catchup format presets, and `rtp2httpd` replay; RTSP unicast replay supports seeking<br>
<span style="color:#22c55e">✔</span> **Timeshift** - Drag to review live history in real time, with seeking bounded by program boundaries and the current buffer window<br>
<span style="color:#22c55e">✔</span> **HTTP/RTSP Headers** - Customize User-Agent, Referer, and Cookie; RTSP supports TCP/UDP/HTTP tunnel transports and standard authentication<br>
<span style="color:#22c55e">✔</span> **Subtitles & Audio Tracks** - Switch embedded subtitles and configure preferred audio and subtitle languages<br>
<span style="color:#22c55e">✔</span> **Channel Management** - Groups, search, favorites, history, group sorting, and R/T capability indicators

### Playback Optimization & Reliability

<span style="color:#22c55e">✔</span> **Hardware Decoding** - Automatic switching between D3D11VA/DXVA2/NVDEC/software decoding<br>
<span style="color:#22c55e">✔</span> **Deinterlacing** - 1080i/720i optimization with yadif/bwdif algorithms and field-order selection<br>
<span style="color:#22c55e">✔</span> **Audio Settings** - Volume gain, maximum volume, and audio delay<br>
<span style="color:#22c55e">✔</span> **Speed Control** - 0.5×–5.0× playback with pitch correction for timeshift, catchup, and VOD; speed changes are disabled for live TV<br>
<span style="color:#22c55e">✔</span> **Connection Preheating** - Pre-establishes connections to speed up channel switching<br>
<span style="color:#22c55e">✔</span> **Startup & Weak-Network Recovery** - Restores the last channel after startup settles; catchup/timeshift automatically rebuilds the session and retries when no video appears; recognizes multicast across all of `224.0.0.0/4`, releases old connections on channel changes, and rebuilds once when a single source fails<br>
<span style="color:#22c55e">✔</span> **Playback Memory & Input Safety** - Independently remembers the last playlist, the last channel per playlist, and the chosen source per channel; supports single- or double-click channel switching and automatically hides the cursor in fullscreen when the mouse stops moving<br>
<span style="color:#22c55e">✔</span> **Diagnostic Logs** - Real-time debug window, per-instance mpv logs with rotation, and one-key log bundle export with F1 for troubleshooting playback issues

### Channel Browsing & Multi-Screen

<span style="color:#22c55e">✔</span> **In-Player Channel Browsing** - The top-bar Browse entry opens a six-tile (2×3) or nine-tile (3×3) grid inside the current playback area; choose the browsing scope and mode, then click any tile to play its channel<br>
<span style="color:#22c55e">✔</span> **Rotating Preview** - A single preview decoder walks the complete channel list and keeps recent frames in visited tiles; each tile pauses 1–30 seconds, failed channels retry after an independent cooldown, and a full failure falls back to thumbnail rotation; the current tile is audible by default with its own volume slider<br>
<span style="color:#22c55e">✔</span> **Real-Time Multi-View** - Every visible tile decodes and plays independently while its picture stays muted; optional Hover Audio uses a dedicated audio-only decoder for the hovered tile only, stops when you leave, and provides debounce plus its own volume<br>
<span style="color:#22c55e">✔</span> **Channel Snapshot Preview** - Hover the channel list to see a live snapshot, with a customizable preview size (requires rtp2httpd support for `X-Request-Snapshot`)<br>
<span style="color:#22c55e">✔</span> **Multi-Screen Playback** - Watch 4/6/9 screens simultaneously with number-key selection

### Recording & Reminders

<span style="color:#22c55e">✔</span> **Local Recording** - Record directly to local disk with recording list management and completion notifications<br>
<span style="color:#22c55e">✔</span> **WebDAV Upload** - Automatically upload recordings to a WebDAV server, with an upload queue and retry after failures<br>
<span style="color:#22c55e">✔</span> **Scheduled Recording** - Foreground/background modes with custom durations or scheduled auto-stop<br>
<span style="color:#22c55e">✔</span> **Program Reminders** - Pop-up notifications when a program starts, with reminder-only mode, auto-play policies, and a countdown

### VOD Resources

<span style="color:#22c55e">✔</span> **Custom VOD Source Aggregation** - Users can add their own AppleCMS JSON/XML providers for aggregated search across sites, category filters, pagination, deduplication, and multi-line episode selection<br>
<span style="color:#22c55e">✔</span> **Douban Ratings & Metadata** - Ratings, genres, regions, directors, cast, and synopses; direct or user-defined data/poster proxies, with automatic fallback to the original poster on failure<br>
<span style="color:#22c55e">✔</span> **Categories & Rankings** - Dynamic provider categories and Douban Movie Top 250; ranking cards return to search for the title across configured providers<br>
<span style="color:#22c55e">✔</span> **Watch History & Resume** - Poster cards show progress, episode, update date, and synopsis; multiple sites and lines can fail over, with per-episode resume and a browser fallback<br>
<span style="color:#22c55e">✔</span> **VOD Playback Enhancements** - 0.5×–5.0× speed, optional autoplay of the next episode, previous/next episode, and per-series intro/outro skipping<br>
<span style="color:#22c55e">✔</span> **Disabled by Default & Safety Boundaries** - VOD is off by default and requires acknowledging a risk notice before enabling; the default opens the provider page in your browser, built-in direct playback requires an explicit choice and lawful sources, and the project bundles, provides, and recommends no providers

### Interface & Interaction

<span style="color:#22c55e">✔</span> **Dark/Light Theme** - Adapted for Windows 10/11 with a consistent palette across fullscreen and overlays<br>
<span style="color:#22c55e">✔</span> **Single-Window Fullscreen** - The main window enters fullscreen itself while the floating controls, EPG timeline, drawers, and other overlays remain available<br>
<span style="color:#22c55e">✔</span> **Side Drawers** - Channel list (right), EPG (left), and VOD resources drawer, each expanding or collapsing as needed<br>
<span style="color:#22c55e">✔</span> **Compact Mode** - A compact window layout for smaller screens<br>
<span style="color:#22c55e">✔</span> **System Tray** - A persistent tray icon with quick actions, plus a remembered close behavior<br>
<span style="color:#22c55e">✔</span> **Keyboard Shortcuts** - Comprehensive keyboard shortcuts with a built-in help window<br>
<span style="color:#22c55e">✔</span> **Playback Info Overlay** - Shows playback type, channel/title, program/episode, and source in the title bar and at the top of the video; supports timed hide, always show, or always hide

### Remote Control & Voice

<span style="color:#22c55e">✔</span> **Web Remote Control** - A standard remote pad and a full control interface for playback, channels, EPG, sources, reminders, and recordings, with the chosen layout remembered<br>
<span style="color:#22c55e">✔</span> **HTTPS & PWA** - One port serves both HTTP and HTTPS, with an embedded self-signed certificate that is issued and renewed automatically; the page installs to a phone's home screen and runs standalone. See [HTTPS and Certificates](./web-remote#https-and-certificates)<br>
<span style="color:#22c55e">✔</span> **On-Device Offline Voice Control** - The phone remote uploads segmented microphone recordings for local recognition after an optional offline model is downloaded; use natural language to switch channels, adjust volume, control playback, query EPG, or catch up on programs by date and time, with spoken replies and no audio or recognition results uploaded to the cloud<br>
<span style="color:#22c55e">✔</span> **Siri & Android Assistant Integration** - The built-in local `/api/voice` endpoint lets Apple Shortcuts or Android assistants/automation apps send natural-language sentences or fixed actions and return speakable results; voice grammar packs can be updated and verified independently<br>
<span style="color:#22c55e">✔</span> **Multi-language** - Simplified Chinese, Traditional Chinese, English, Русский

### Gateway Discovery & Source Management

<span style="color:#22c55e">✔</span> **LAN Gateway Discovery** - The top-bar Discover entry scans private network ranges and common ports, identifies `rtp2httpd` and OmniIPTV_Engine, and imports a gateway as a regular remote source after verifying its M3U is playable; manual addresses and rescans are supported<br>
<span style="color:#22c55e">✔</span> **Gateway Credential Protection** - Protected `rtp2httpd` instances are verified individually, access tokens can be stored encrypted, and credentials stay out of logs and playlist caches; OmniIPTV administrator tokens are never requested<br>
<span style="color:#22c55e">✔</span> **Source Health Detection** - Background HTTP HEAD probing displays source health in real time<br>
<span style="color:#22c55e">✔</span> **Source Status Indicator** - Green/red ellipses in the channel list make healthy sources easy to spot<br>
<span style="color:#22c55e">✔</span> **Right-click Source Menu** - View every source's health and latency, and switch sources manually<br>
<span style="color:#22c55e">✔</span> **Automatic Failover** - Switches to the next source or a healthy backup automatically when the primary source fails

## <span style="font-size:1.2em">🚧</span> In Progress

<span style="color:#f59e0b">⚙</span> **Reminder Notification Entrance Animations** - Extend the existing fade-out with fade-in and slide-in entrance animations

## <span style="font-size:1.2em">📌</span> Future Plans

<span style="color:#6b7280">○</span> **RSS VOD Sources** - Let RSS feeds configured by users take part in VOD search and browsing; the current release reports them as unsupported<br>
<span style="color:#6b7280">○</span> **Cloud Recording (PVR)** - Record programs directly to remote storage<br>
<span style="color:#6b7280">○</span> **Expanded Catchup Templates** - Support `{catchup-id}` and more provider placeholders to improve compatibility with catchup services<br>
<span style="color:#6b7280">○</span> **Playback Pipeline Optimization** - Further reduce channel-switch latency and improve stability on weak networks and under heavy load<br>
<span style="color:#6b7280">○</span> **Test Coverage Expansion** - Continue adding unit tests for the playback state machine, recording index, EPG synchronization, and related areas<br>
<span style="color:#6b7280">○</span> **Recording Experience Enhancement** - Improve live recording status synchronization, remote metadata consistency, and cross-device management
