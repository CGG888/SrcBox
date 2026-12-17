---
layout: home

hero:
  name: "源匣 (SrcBox)"
  text: "高效能 Windows IPTV 播放器"
  tagline: "基於 libmpv 核心，支援 EPG、時移回看、Web 遠程控制、極速切台的現代化 IPTV 播放工具。"
  image:
    src: /logo.svg
    alt: 源匣 Logo
  actions:
    - theme: brand
      text: 開始使用
      link: /zh-TW/guide/
    - theme: alt
      text: 訪問 GitHub
      link: https://github.com/CGG888/SrcBox

features:
  - title: FCC 極速切台
    details: 毫秒級快速切台，告別傳統 IPTV 的漫長等待
    icon: ⚡
  - title: M3U + EPG
    details: 支援本地/遠程 M3U 播放列表，完整 XMLTV 電子節目單
    icon: 📺
  - title: 時移與回看
    details: 即時拖動回看直播歷史，模板自動生成回放連結
    icon: ⏪
  - title: 預約錄製
    details: 前台/後台雙模式錄製，支援 WebDAV 雲端同步
    icon: 🎬
  - title: 多屏播放
    details: 支援 4/6/9 屏幕同時觀看，數字鍵快速切換
    icon: 🖥️
  - title: Web 遠程控制
    details: 瀏覽器直接操控播放器，隨時隨地掌控電視
    icon: 📱
  - title: 硬體解碼
    details: D3D11VA/DXVA2/NVDEC/軟體多模式自動切換
    icon: 🔧
  - title: 頻道管理
    details: 分組、搜尋、收藏、歷史，靈活的列表管理
    icon: 📋
---

<ClientOnly>
  <VideoShowcase locale="zh-TW" />
</ClientOnly>

<ClientOnly>
  <ScreenshotGallery locale="zh-TW" />
</ClientOnly>

<ClientOnly>
  <TechStack locale="zh-TW" />
</ClientOnly>

<ClientOnly>
  <HelpSection locale="zh-TW" />
</ClientOnly>

<div class="disclaimer">
  <strong>使用須知與免責聲明：</strong> 本專案僅供學習、研究與技術交流使用，不得用於商業或非法用途。本專案不提供、不託管、不分發任何 m3u 播放清單、頻道數據、採集站或影視內容，第三方來源與接口均由使用者自行設定並自行承擔責任。請在下載、安裝或測試後 <strong>24 小時內自行刪除</strong> 相關程式與快取。如權利人認為本專案（含程式碼、文件、截圖）侵犯了您的合法權益，請透過 <a href="https://github.com/CGG888/SrcBox/issues">GitHub Issues</a> 聯繫並提供權屬證明與具體位置，核實後我們將及時刪除或修改。本軟體基於 MIT 協議開源，詳見 <a href="https://github.com/CGG888/SrcBox/blob/main/LICENSE.txt">LICENSE.txt</a>。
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
