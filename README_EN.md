# SrcBox (Windows / WPF)

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](./LICENSE.txt)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows-0078D6)](https://www.microsoft.com/windows)
[![Version](https://img.shields.io/github/v/release/CGG888/SrcBox?display_name=tag&color=58a6ff)](https://github.com/CGG888/SrcBox/releases/latest)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](http://makeapullrequest.com)

[English](./README_EN.md) | [中文](./README.md)

**SrcBox** is a high-performance, modern IPTV player for Windows. Built on **libmpv** with a **WPF** UI, it supports M3U playlists, XMLTV EPG, timeshift and catchup, scheduled recording, multi-screen playback, web remote control, and user-configured third-party VOD aggregation, Douban metadata and category/ranking browsing.

[⬇️ Download Latest](https://github.com/CGG888/SrcBox/releases) | [📖 Documentation](https://srcbox.top/en) | [🐛 Report Issues](https://github.com/CGG888/SrcBox/issues)

---

## Notice & Disclaimer

> **Please read the following carefully before use. By downloading, installing or using this software, you acknowledge and agree to the following statements.**

- **For learning and technical research only**: This is an open-source project for learning and technical research, including player development, streaming protocols and UI implementation. It must not be used for commercial purposes, public distribution of infringing content, or any use that violates local laws and regulations.
- **Delete within 24 hours**: This project is intended for short-term learning, testing and evaluation only. After downloading, installing or testing, please **delete the program, caches and downloaded content within 24 hours**. Do not use it long-term or distribute it to others.
- **No content sources included**: This project does not provide, host, cache or distribute any video content, and does not bundle any M3U playlists, channel data, VOD collection sites or video resources. All playback addresses and third-party APIs are configured by users, who are responsible for verifying their legality. The project does not recommend or direct users to any illegal source.
- **Third-party content and data**: Copyrights and data rights for videos, channels, posters, ratings, synopses and other content belong to their respective owners. Douban-related data is requested on demand from public endpoints and cached locally; it is not affiliated with or endorsed by Douban.
- **Infringement contact and removal**: If a rights holder believes that any content in this project (code, README, documentation, screenshots or release notes) infringes their rights, please contact us via GitHub Issues (<https://github.com/CGG888/SrcBox/issues>) with proof of ownership, the exact page/file location and contact details. We will promptly remove, modify or disconnect the relevant content after verification.
- **Disclaimer and limitation of liability**: This project is provided "as is" under the MIT License, without warranties of any kind, express or implied. Users are solely responsible for any legal liability or dispute arising from their own configuration, use or distribution of third-party playback sources, APIs or content. The project does not guarantee that any third-party API is available, lawful or persistent.

## Features

## Features

| Feature | Description |
|:---:|------|
| ⚡ **FCC Fast Zapping** | Millisecond-level channel switching |
| 📸 **Channel Preview** | Hover to preview channels, requires rtp2httpd |
| 📺 **M3U + EPG** | Local/remote M3U playlists, full XMLTV EPG with progressive per-source loading |
| ⏪ **Timeshift & Catchup** | Real-time seeking in live streams; catchup links generated from templates |
| 🎬 **Scheduled Recording** | Foreground/background recording with WebDAV cloud sync and restore |
| 🖥️ **Multi-Screen** | 4/6/9-screen simultaneous viewing, quick switching with number keys |
| 📱 **Web Remote** | Scan and control the player from your phone: standard remote pad + full interface |
| 🔒 **HTTPS & PWA** | One port serves both http and https, built-in certificate, installable to the home screen |
| 🎙️ **Voice Control (Optional)** | Microphone button on the remote page, on-device offline speech recognition and spoken feedback |
| 🔧 **Hardware Decoding** | D3D11VA/DXVA2/NVDEC/Software auto-switch |
| 📋 **Channel Management** | Groups, search, favorites, history, pin and minimal mode |
| 🎞️ **Subtitles & Audio Tracks** | Embedded subtitle switching and preferred audio/subtitle language settings |
| 🔊 **Volume & Memory** | Volume normalization/boost limit; remembers the last channel per M3U source and the last source per channel |
| 🪟 **Playback Info Overlay** | Title bar center and top-of-video overlay show type, title/channel, episode/programme and source; timed auto-hide, always show, or always hide |
| 🎬 **VOD Resource Aggregation** | Aggregate user-configured AppleCMS APIs (JSON / XML) for search, categories and watch history, with bottom panel / right drawer and load-more pagination |
| 📚 **Douban Metadata & Proxies** | Ratings, genres, region, directors, cast and synopsis auto-enrichment; Douban data/image proxies support Direct or a user-supplied custom proxy only, with automatic original-image fallback |
| 🗂️ **Categories, Rankings & Top 250** | Primary categories: Movies / TV / Variety / Anime / Documentary / Shorts / Rankings; dynamic secondary filters; Rankings includes Douban Movie Top 250 |
| 🕘 **VOD History & Speed** | Watch history poster cards with resume progress; VOD speed 0.5x–5.0x; per-series intro/outro skipping (speed disabled for live) |
| 🌐 **Localized UI** | Simplified Chinese / Traditional Chinese / English / Русский |

## System Requirements & Shortcuts

| System Requirements | |
|:---:|------|
| **OS** | Windows 10 / 11 (x64) |
| **Runtime** | .NET 8 Desktop Runtime (bundled with the installer; building from source recommends the .NET 10.0 SDK, global.json accepts 8.0.423 and later, and the output still targets net8.0) |
| **Dependency** | libmpv-2.dll (included in repo) |

| Common Shortcuts | |
|:---:|------|
| `Space` | Play/Pause |
| `Enter` | Toggle Fullscreen |
| `↑↓` | Switch Channel |
| `E` | EPG Guide |
| `L` | Channel List |
| `R` | Start/Stop Recording |

## Web Remote (Phone Remote)

Once enabled, scan the QR code in Settings and the remote opens in your phone browser — no app to install:

- **Two layouts**: a standard remote pad (D-pad, number keys, volume, source switch/mute, fullscreen) and the full interface (status, playback controls, channel list, EPG, sources, reminders and recordings); the choice is remembered
- **HTTP + HTTPS on one port**: the same port serves both `http://` and `https://`; the built-in self-signed certificate can be downloaded from Settings or the remote page (install it as a CA certificate on Android, install the profile and enable full trust on iPhone)
- **Install to the home screen (PWA)**: "Install app" on Android Chrome/Edge, or Share → "Add to Home Screen" on iOS Safari; it then runs full screen in its own window
- **Tuning feedback**: when you switch channels from the phone, the player shows the same channel number you entered
- **Voice control (optional)**: a microphone button appears on the remote page; after downloading an offline speech model, recognition runs locally on the PC, with optional spoken feedback and a local voice-assistant HTTP API

See the [Web Remote documentation](https://srcbox.top/en/guide/web-remote) for the full steps.

## VOD Resources & Douban Metadata

After enabling VOD and adding your own lawful AppleCMS APIs (JSON / XML) under Settings → VOD, you can browse the resources you configured in the bottom panel or right drawer. This feature is for learning and technical research only; please delete the program and caches within 24 hours after use:

- **Two layouts**: bottom VOD panel and right drawer share the same "VOD Resources" toggle; entering VOD automatically collapses the programme guide and channel list
- **Search & categories**: cross-site aggregated search with deduplication and load-more pagination; primary and secondary category filters dynamically merged from each site's actual categories
- **Rankings**: the "Rankings" primary category exposes 13 Douban lists including Movie Top 250, Weekly Movie Favorites, Real-Time Hot Movies/TV, classic genre lists and trending drama lists (paginated; clicking a card only jumps to search and looks up the title in your added sites, never opens a playable source automatically)
- **Filters**: time, region and genre filters cover search, category and latest lists, consistent across the desktop dock and the web VOD remote
- **Adult content protection**: optional password-protected filtering that matches site categories, genres, titles and source flags, hiding related items and categories across search, categories, history, favorites and the web VOD remote
- **Douban metadata**: rating badge, genres, region, directors, cast and synopsis; falls back to the source site's description when Douban has none
- **Proxy settings**: data and image proxies support only Direct (default) or a user-supplied custom proxy; custom proxy traffic goes through a third-party server; failed image proxies automatically fall back to the original URL
- **Watch history**: poster cards with progress, episode, update date and synopsis, resumable playback and local persistence
- **Speed & skipping**: VOD supports 0.5x–5.0x speed; intro/outro skipping can be toggled, markers set/cleared from the speed menu and saved per series
- **Consent & safe defaults**: VOD is off by default and enabling it requires acknowledging the risk notice. After enabling, the default is "Open site page in browser"; built-in direct playback (mpv m3u8 extraction) is an explicit opt-in, and auto-next episode / showing primary-site latest on empty search are off by default. Collection sites are configured by users; this project does not bundle, provide or recommend any site. RSS collection sites are not supported yet

## Logo Library

[**M3U Logos**](https://m3u-logos.srcbox.top/) is the official TV & radio logo collection maintained for SrcBox: 4,000+ logos (300×180 PNG, with alias index), searchable, previewable and downloadable online.

- **Browse online**: visit [m3u-logos.srcbox.top](https://m3u-logos.srcbox.top/) to search logos, preview them or copy direct links (GitHub Raw / jsDelivr / gh-proxy routes available)
- **Use in SrcBox**: fill the logo address in "Settings → Logo" with a template; `{name}` is replaced by the channel name. The jsDelivr route is recommended:

```text
https://gcore.jsdelivr.net/gh/CGG888/m3u-logos@main/tv/{name}.png
```

- **Index file**: `data/logos.json` (site API <https://m3u-logos.srcbox.top/api/v1/logos.json>) provides `name`, `aliases`, `path` fields for tooling integration
- See the [official docs · Configuration](https://srcbox.top/en/guide/configuration.html) for details.

## Recent Updates (v1.1.33)

- 🎙️ **Realtime speech-to-text & translated subtitles** - WASAPI loopback capture plus a local offline SenseVoice model for realtime transcription, with SSE-streamed translations shown block by block; adaptive VAD for low volume, non-speech filtering, paginated long subtitles, glossary and context injection
- 🌐 **Translation integrations** - Baidu Translate general text API added; DeepSeek dual endpoints (OpenAI / Anthropic); unified compatibility with OpenAI Chat, Anthropic Messages and OpenAI Responses API formats; persistent model list cache
- 🖥️ **Multi-screen hardware decoding** - Tiles now use copy-back hardware decoding: GPU Decode is no longer 0 and CPU usage grows far more slowly; new Multi-screen decoder setting with automatic verification and frame-drop fallback, right-click a tile to see the decoder in use
- 🔊 **Unified multi-screen volume** - Initial volume comes from the playback setting (no longer hard-coded to 60); adjusting any tile applies to all tiles; switching focus only toggles mute
- 🔁 **Smart live reconnect** - On live EOF or unresponsiveness the channel is kept and retried within a wait budget (default 30 s, configurable 5–120 s) with fast first retry and probe-driven recovery; VOD/replay unaffected
- ✨ **UI & interaction** - Redesigned settings dialog; Tab media info panel; magnetic window edge snapping; resize the window from video edges when side panels are closed; volume slider and mute fixes

[v1.1.33 release notes →](https://github.com/CGG888/SrcBox/releases/tag/v1.1.33) | [v1.1.32 stable →](https://github.com/CGG888/SrcBox/releases/tag/v1.1.32) | [View All Updates →](https://github.com/CGG888/SrcBox/releases)

## Architecture

| Layer | Description |
|------|-------------|
| **UI Layer** | WPF (ModernWpf) modern interaction |
| **Architecture** | `Architecture/` (Application/Platform/Presentation) |
| **Interop** | `MpvPlayer.cs` + `MpvPlayerEngineAdapter` wrapping libmpv |
| **Services** | `M3UParser`, `EpgService`, `VodAggregator`, `DoubanClient`, `WebRemote`, `WebDAV`, etc. |

## Quick Start

```powershell
# Build
dotnet build

# Run
dotnet run

# Test
dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
```

## Documentation

| Language | Link |
|----------|------|
| 简体中文 | [srcbox.top](https://srcbox.top) |
| 繁體中文 | [srcbox.top/zh-TW](https://srcbox.top/zh-TW) |
| English | [srcbox.top/en](https://srcbox.top/en) |
| Русский | [srcbox.top/ru](https://srcbox.top/ru) |

## Privacy Policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

The following describes these practices in detail:

- All configurations, playlists, EPG caches, VOD history and skip markers are stored locally on your device
- Network requests are only made to access user-configured M3U/EPG sources, collection sites and Douban metadata (with optional proxies), check for updates, and serve Web Remote on the local network
- The project does not upload user configurations or viewing data to project servers; WebDAV backups only go to storage you configure yourself

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- **Authors**: CGG888 (Chao Luo) maintains the source code and has write access; authors may modify source without additional review
- **Reviewers**: CGG888 (Chao Luo) reviews pull requests from external contributors before merge; external contributors do not have approval rights
- **Approvers**: CGG888 (Chao Luo) manually reviews and approves every production signing request in SignPath before a production signature is released
- Only SrcBox applications and installers built by this repository's GitHub Actions workflows are signed; third-party components are not signed with this project's SignPath allocation
- All project members with access to the repository or the SignPath organization must enable multi-factor authentication (MFA) on both GitHub and SignPath

See the [Code signing policy](./CODE_SIGNING_POLICY.md) for the full roles, signing scope and release approval process, and [.signpath/README.md](./.signpath/README.md) for the maintainer configuration.

## Screenshots

- Main Interface  
  ![main](docs/screenshots/main.png)

- EPG guide  
  ![epg](docs/screenshots/epg.png)

- Channel browsing · Snapshot rotation  
  ![browse-rotate](docs/screenshots/browse-rotate.png)

- Channel browsing · Live wall  
  ![browse-live](docs/screenshots/browse-live.png)

- Settings  
  ![settings](docs/screenshots/settings.png)

- Discover LAN gateways  
  ![discover](docs/screenshots/discover.png)

- Channel snapshot preview  
  ![videosnapshot](docs/screenshots/videosnapshot.png)

- Web Remote (standard pad · dark / full interface · dark)  
  ![remote-pad-dark](docs/screenshots/web-remote-pad-dark.png)
  ![remote-full-dark](docs/screenshots/web-remote-full-dark.png)

---

## Contributing

Contributions are welcome, including bug reports, documentation improvements, translations and code. Before participating, please read:

- [Contributing Guide](./CONTRIBUTING.md): development setup, coding conventions, testing and pull request process
- [Code of Conduct](./CODE_OF_CONDUCT.md): expected community behavior and private reporting
- [Security Policy](./SECURITY.md): supported versions, scope and confidential vulnerability reporting

Please do not disclose security vulnerability details publicly; report them privately according to the Security Policy.

---

## License

This project is open source under the [MIT License](./LICENSE.txt). You are free to use, modify, and distribute it, provided the original copyright notice is retained.

The MIT License applies only to this project's own code and does not grant any rights to third-party videos, channels, data or other content; the project does not bundle or distribute any third-party content. Users must comply with the laws and regulations of their jurisdiction and with third-party terms of service.

## Acknowledgments

Thanks to the following open-source projects, tools, and organizations (see [THIRD-PARTY-NOTICES.txt](./THIRD-PARTY-NOTICES.txt) for full third-party notices):

- [libmpv](https://mpv.io/) - Powerful cross-platform media playback engine
- [ModernWpf](https://github.com/AngelSoyoso/ModernWpf) - Modern WPF UI library
- [VitePress](https://vitepress.dev/) - Static documentation site generator
- [Downloader](https://github.com/bezzad/Downloader) - Multi-threaded segmented downloader (used by the updater)
- [SixLabors.ImageSharp](https://github.com/SixLabors/ImageSharp) - Pure-managed WebP poster codec
- [QRCoder](https://github.com/codebude/QRCoder) - QR code generation (Web Remote)
- [Microsoft.Xaml.Behaviors.Wpf](https://github.com/microsoft/XamlBehaviorsWpf) - XAML behaviors (channel preview popup)
- [ManySpeech](https://github.com/manyeyes/ManySpeech) - Offline speech recognition (AliParaformer)
- [Inno Setup](https://jrsoftware.org/isinfo.php) - Windows installer authoring
- [rtp2httpd](https://github.com/stackia/rtp2httpd) - HTTP snapshot service required for channel preview (optional)
- [OmniIPTV Engine](https://github.com/CGG888/OmniIPTV_Engine) - LAN IPTV gateway and playlist service (optional gateway discovery and import)
- [SignPath Foundation](https://signpath.org/) and [SignPath.io](https://about.signpath.io/) - Code signing certificates and hosted code signing services for open-source projects
