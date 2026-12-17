---
layout: home

hero:
  name: "SrcBox"
  text: "High Performance Windows IPTV Player"
  tagline: "Based on libmpv, supporting EPG, timeshift, Web remote control, and ultra-fast channel switching."
  image:
    src: /logo.svg
    alt: SrcBox Logo
  actions:
    - theme: brand
      text: Get Started
      link: /en/guide/
    - theme: alt
      text: GitHub
      link: https://github.com/CGG888/SrcBox

features:
  - title: FCC Fast Zapping
    details: Millisecond-level channel switching, no more waiting
    icon: ⚡
  - title: M3U + EPG
    details: Local/remote M3U playlists, full XMLTV program guide
    icon: 📺
  - title: Timeshift & Catchup
    details: Real-time seeking in live streams, template-based catchup
    icon: ⏪
  - title: Scheduled Recording
    details: Foreground/background modes, WebDAV cloud sync
    icon: 🎬
  - title: Multi-Screen
    details: 4/6/9 screen simultaneous viewing, number keys quick switch
    icon: 🖥️
  - title: Web Remote
    details: Control player from browser, anywhere access
    icon: 📱
  - title: Hardware Decoding
    details: D3D11VA/DXVA2/NVDEC/software auto-switch
    icon: 🔧
  - title: Channel Management
    details: Groups, search, favorites, history - flexible list control
    icon: 📋
---

<ClientOnly>
  <VideoShowcase locale="en" />
</ClientOnly>

<ClientOnly>
  <ScreenshotGallery locale="en" />
</ClientOnly>

<ClientOnly>
  <TechStack locale="en" />
</ClientOnly>

<ClientOnly>
  <HelpSection locale="en" />
</ClientOnly>

<div class="disclaimer">
  <strong>Notice &amp; Disclaimer:</strong> This project is for learning, research and technical exchange only and must not be used commercially or unlawfully. It does not provide, host or distribute any m3u playlists, channel data, collection sites or video content; all third-party sources and APIs are configured by users, who bear full responsibility. After downloading, installing or testing, please <strong>delete the program and caches within 24 hours</strong>. If a rights holder believes that any content in this project (code, documentation or screenshots) infringes their rights, please contact us via <a href="https://github.com/CGG888/SrcBox/issues">GitHub Issues</a> with proof of ownership and the exact location; we will promptly remove or modify the relevant content after verification. This software is open source under the MIT License. See <a href="https://github.com/CGG888/SrcBox/blob/main/LICENSE.txt">LICENSE.txt</a>.
</div>

<style>
/* Hide volume controls for WebKit browsers */
video::-webkit-media-controls-volume-slider,
video::-webkit-media-controls-mute-button,
video::-webkit-media-controls-volume-control-hover-background,
video::-webkit-media-controls-volume-panel {
  display: none !important;
}

.disclaimer {
  max-width: 800px;
  margin: 60px auto;
  padding: 20px;
  background: var(--vp-c-bg-soft);
  border: 1px solid var(--vp-c-border);
  border-radius: 12px;
  font-size: 0.9rem;
  color: var(--vp-c-text-2);
  text-align: center;
}
</style>
