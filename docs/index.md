---
layout: home

hero:
  name: "源匣 (SrcBox)"
  text: "高性能 Windows IPTV 播放器"
  tagline: "基于 libmpv 内核，支持 EPG、时移回看、Web 远程控制、极速切台的现代化 IPTV 播放工具。"
  image:
    src: /logo.svg
    alt: 源匣 Logo
  actions:
    - theme: brand
      text: 开始使用
      link: /guide/
    - theme: alt
      text: 访问 GitHub
      link: https://github.com/CGG888/SrcBox

features:
  - title: FCC 极速切台
    details: 毫秒级快速切台，告别传统 IPTV 的漫长等待
    icon: ⚡
  - title: 频道快照预览
    details: 鼠标悬停频道显示实时预览截图，需要 rtp2httpd 支持 X-Request-Snapshot
    icon: 📸
  - title: 时移与回看
    details: 实时拖动回看直播历史，模板自动生成回放链接
    icon: ⏪
  - title: 预约录制
    details: 前台/后台双模式录制，支持 WebDAV 云端同步
    icon: 🎬
  - title: 多屏播放
    details: 支持 4/6/9 屏幕同时观看，数字键快速切换
    icon: 🖥️
  - title: Web 远程控制
    details: 浏览器直接操控播放器，同一端口支持 HTTPS，可安装到手机主屏幕
    icon: 📱
  - title: 硬件解码
    details: D3D11VA/DXVA2/NVDEC/软件多模式自动切换
    icon: 🔧
  - title: 频道管理
    details: 分组、搜索、收藏、历史，灵活的列表管理
    icon: 📋
---

<ClientOnly>
  <VideoShowcase locale="zh" />
</ClientOnly>

<ClientOnly>
  <ScreenshotGallery locale="zh" />
</ClientOnly>

<ClientOnly>
  <TechStack locale="zh" />
</ClientOnly>

<ClientOnly>
  <HelpSection locale="zh" />
</ClientOnly>

<div class="disclaimer">
  <strong>使用须知与免责声明：</strong> 本项目仅供学习、研究与技术交流使用，不得用于商业或非法用途。本项目不提供、不托管、不分发任何 m3u 播放列表、频道数据、采集站或影视内容，第三方源与接口均由用户自行配置并自行承担责任。请在下载、安装或测试后 <strong>24 小时内自行删除</strong> 相关程序与缓存。如权利人认为本项目（含代码、文档、截图）侵犯了您的合法权益，请通过 <a href="https://github.com/CGG888/SrcBox/issues">GitHub Issues</a> 联系并提供权属证明与具体位置，核实后我们将及时删除或修改。本软件基于 MIT 协议开源，使用前请阅读 <a href="https://github.com/CGG888/SrcBox/blob/main/LICENSE.txt">LICENSE.txt</a>。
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
