# 源匣（SrcBox）（Windows / WPF）

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](./LICENSE.txt)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows-0078D6)](https://www.microsoft.com/windows)
[![Version](https://img.shields.io/github/v/release/CGG888/SrcBox?display_name=tag&color=58a6ff)](https://github.com/CGG888/SrcBox/releases/latest)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](http://makeapullrequest.com)

[English](./README_EN.md) | [中文](./README.md)

**源匣（SrcBox）** 是一款专为 Windows 平台打造的高性能、现代化 IPTV 播放器。基于 **libmpv** 播放内核，结合 **WPF** 现代化界面，支持 M3U 播放列表、EPG 电子节目单、时移回看、预约录制、多屏播放、Web 远程控制，并支持用户自行配置第三方接口的点播聚合、豆瓣资料与分类榜单等增强功能。

[⬇️ 下载最新版本](https://github.com/CGG888/SrcBox/releases) | [📖 官方文档](https://srcbox.top) | [🐛 问题反馈](https://github.com/CGG888/SrcBox/issues)

---

## 使用须知与免责声明

> **请在使用前仔细阅读以下内容；下载、安装或使用本软件，即表示您已理解并同意以下声明。**

- **仅供学习与技术研究**：本项目为开源技术学习与研究项目，仅用于学习播放器开发、流媒体协议和界面实现，不得用于商业用途、公开传播侵权内容或任何违反当地法律法规的用途。
- **请于 24 小时内自行删除**：本项目仅供短期学习、测试和评估使用。请在下载、安装或测试完成后 **24 小时内自行删除相关程序、缓存和下载内容**，不要长期使用或向他人分发。
- **不提供任何内容源**：本项目不提供、不托管、不缓存、不分发任何视频内容，不内置任何 M3U 播放列表、频道数据、点播采集站或影视资源；软件内所有播放地址和第三方接口均由用户自行配置，用户应自行确认其来源合法并承担相应责任。本项目不推荐、不引导用户使用任何非法来源。
- **第三方内容与数据**：视频、频道、海报、评分、简介等内容的版权及数据权利归各自权利人所有。豆瓣相关资料来自公开接口，仅按需请求并做本地缓存，与豆瓣官方无关。
- **侵权联系与删除**：如权利人认为本项目（包括代码、README、文档、截图或发布说明）中的任何内容侵犯了您的合法权益，请通过 GitHub Issues（<https://github.com/CGG888/SrcBox/issues>）联系本项目，并提供权属证明、具体页面/文件位置和联系方式。我们将在核实后及时删除、修改或断开相关内容。
- **免责与责任限制**：本项目按 MIT 协议“按现状”提供，不作任何明示或暗示的担保。用户因自行配置、使用或传播第三方播放源、接口或内容而产生的法律责任和纠纷，由用户自行承担。本项目不保证任何第三方接口的可用性、合法性或持续存在。

## 功能特性

## 功能特性

| 功能 | 说明 |
|:---:|------|
| ⚡ **FCC 极速切台** | 毫秒级快速切台，告别传统 IPTV 的漫长等待 |
| 📸 **频道快照预览** | 鼠标悬停频道显示实时预览，需要 rtp2httpd 支持 |
| 📺 **M3U + EPG** | 支持本地/远程 M3U 播放列表，完整 XMLTV 电子节目单，节目单按源渐进加载 |
| ⏪ **时移与回看** | 实时拖动回看直播历史，模板自动生成回放链接 |
| 🎬 **预约录制** | 前台/后台双模式录制，支持 WebDAV 云端同步与恢复 |
| 🖥️ **多屏播放** | 支持 4/6/9 屏幕同时观看，数字键快速切换 |
| 📱 **Web 远程控制** | 手机扫码即用：标准遥控盘与完整界面，换台、回看、预约、录制管理 |
| 🔒 **HTTPS 与 PWA** | 单端口同时提供 http / https，内置自签证书，可安装到手机主屏幕 |
| 🎙️ **语音控制（可选）** | 遥控页面麦克风按钮，支持本机离线语音识别与语音回读 |
| 🔧 **硬件解码** | D3D11VA/DXVA2/NVDEC/软件多模式自动切换 |
| 📋 **频道管理** | 分组、搜索、收藏、历史、置顶与精简模式，灵活的列表管理 |
| 🎞️ **字幕与音轨** | 内嵌字幕切换、首选音轨/字幕语言设置 |
| 🔊 **音量与记忆** | 音量归一/提升上限；按 M3U 源记住频道、按频道记住上次源 |
| 🪟 **播放信息浮层** | 标题栏中央与视频顶部显示类型、片名/频道、集数/节目与来源；浮层支持定时隐藏、始终显示、始终隐藏 |
| 🎬 **点播资源聚合** | 聚合用户自行配置的 AppleCMS 接口（JSON / XML）的搜索、分类与观看历史，支持底部面板/右侧抽屉与分页加载更多 |
| 📚 **豆瓣资料与代理** | 评分、类型、地区、导演、演员与简介自动补全；豆瓣数据/图片代理仅支持直连或自定义代理，图片失败自动回退原图 |
| 🗂️ **分类、榜单与 TOP250** | 一级分类：电影/电视剧/综艺/动漫/纪录片/短剧/排行榜；二级分类动态筛选；排行榜包含豆瓣电影 TOP250 |
| 🕘 **点播历史与倍速** | 观看历史海报卡片、续播进度；点播 0.5x–5.0x 倍速；按剧集保存跳过片头/片尾（直播禁用倍速） |
| 🌐 **多语言界面** | 简体中文 / 繁體中文 / English / Русский |

## 系统需求 & 快捷键

| 系统需求 | |
|:---:|------|
| **操作系统** | Windows 10 / 11 (x64) |
| **运行环境** | .NET 8 Desktop Runtime（安装包已内置；源码构建推荐 .NET 10.0 SDK，`global.json` 兼容 8.0.423 及以上，产物仍为 net8.0） |
| **依赖库** | libmpv-2.dll（仓库根目录提供） |

| 常用快捷键 | |
|:---:|------|
| `Space` | 播放/暂停 |
| `Enter` | 全屏切换 |
| `↑↓` | 切换频道 |
| `E` | EPG 节目单 |
| `L` | 频道列表 |
| `R` | 开始/停止录制 |

## Web 远程控制（手机遥控）

启用后手机扫码即可打开遥控器页面，无需安装 App：

- **两种界面**：标准遥控（方向键、数字键、音量键、换源/静音、全屏）与完整界面（状态、播放控制、频道列表、EPG、源管理、预约与录制管理），选择自动记忆
- **单端口 HTTP + HTTPS**：同一个端口同时提供 `http://` 与 `https://`，内置自签证书可在设置页或遥控器页面下载（Android 装 CA 证书，iPhone 装描述文件并开启完全信任）
- **安装到主屏幕（PWA）**：Android Chrome / Edge 可直接「安装应用」，iOS Safari 通过「添加到主屏幕」安装，独立窗口全屏运行
- **换台联动**：从手机换台时，电视端会显示与遥控器输入一致的频道号
- **语音控制（可选）**：遥控页面显示麦克风按钮；下载离线语音模型后在本机完成识别，也支持语音回读与本地语音助手 HTTP API

详细步骤见 [Web 远程控制文档](https://srcbox.top/guide/web-remote)（[English](https://srcbox.top/en/guide/web-remote)）。

## 点播资源与豆瓣资料

在「设置 → 点播」中启用点播并自行添加合法 AppleCMS 接口（JSON / XML）后，可在播放器底部或右侧抽屉浏览用户自行配置的资源。本功能仅供学习与技术研究，请于使用后 24 小时内自行删除相关程序与缓存：

- **两种布局**：底部点播面板与右侧抽屉，共用「点播资源」展开状态；进入点播时自动收起节目指南与频道列表
- **搜索与分类**：跨采集站聚合搜索、去重与分页加载更多；支持一级分类与二级分类筛选（随采集站实际分类动态合并）
- **排行榜**：一级分类「排行榜」的二级目录包含豆瓣电影 Top250、一周口碑电影榜、实时热门电影/电视、高分经典类型榜与热门剧集榜等 13 个豆瓣榜单（分页加载，点击卡片只会跳转到搜索并在已添加站点中检索片名，不会自动打开播放源）
- **筛选**：支持按时间、地区、类型筛选，覆盖搜索、分类与最新资源，桌面端与 Web 遥控器点播端保持一致
- **成人内容保护**：可设置密码开启成人内容过滤，按站点分类、题材、标题与来源识别并隐藏相关条目与分类，覆盖搜索、分类、历史、收藏与 Web 端
- **豆瓣资料**：评分徽标、类型、地区、导演、演员与简介；来源没有简介时回退到采集站描述
- **代理设置**：豆瓣数据代理与图片代理仅支持直连（默认）或用户自定义代理；自定义代理流量会经过第三方服务器；图片代理失败自动回退原图
- **观看历史**：以海报卡片展示观看进度、集数、更新日期与简介，可继续播放；历史记录本地持久化
- **倍速与跳过**：点播支持 0.5x–5.0x 倍速；可在倍速菜单中开关「跳过片头片尾」、设为片头/设为片尾或清除，按剧集保存
- **风险须知与默认行为**：点播默认关闭，启用前必须阅读并确认风险须知；启用后默认使用「浏览器打开站点播放页」，内置直链播放（mpv 解析 m3u8）需用户主动选择，自动连播与空搜索展示主站最新资源默认关闭；采集站由用户自行配置，本项目不内置、不提供、不推荐任何采集站。RSS 采集站暂不支持

## 台标库

[**M3U Logos**](https://m3u-logos.srcbox.top/) 是 SrcBox 官方维护的电视与广播台标库，收录 4000+ 台标（300×180 PNG，含别名索引），支持在线搜索、预览与下载。

- **在线浏览**：访问 [m3u-logos.srcbox.top](https://m3u-logos.srcbox.top/)，搜索台标、预览或复制原图直链（提供 GitHub Raw / jsDelivr / gh-proxy 三条线路）
- **在播放器中使用**：在「设置 → 台标设置」的台标地址中填写模板，`{name}` 会按频道名自动替换，推荐 jsDelivr 线路：

```text
https://gcore.jsdelivr.net/gh/CGG888/m3u-logos@main/tv/{name}.png
```

- **索引文件**：`data/logos.json`（站点接口 <https://m3u-logos.srcbox.top/api/v1/logos.json>）提供 `name`、`aliases`、`path` 等字段，便于工具批量对接
- 详细说明见[官方文档 · 配置说明](https://srcbox.top/guide/configuration.html)。

## 最近更新 (v1.1.33)

- 🎙️ **实时语音转写与翻译字幕** - WASAPI 回环采集 + 本地 SenseVoice 离线模型实时转写，SSE 流式译文逐块显示；低音量自适应 VAD、非语音过滤、长字幕分页不截断、术语表与上下文注入
- 🌐 **翻译接入扩展** - 新增百度翻译通用文本翻译；DeepSeek 双地址（OpenAI / Anthropic）；统一兼容 OpenAI Chat、Anthropic Messages、OpenAI Responses 三种接口格式；模型列表本地缓存
- 🖥️ **多屏硬件解码** - 多屏画面改用 copy-back 硬件解码，GPU Decode 不再为 0、CPU 占用明显放缓；新增「多屏解码」设置，自动校验与掉帧回退，右键画面可查看实际解码方式
- 🔊 **多屏音量统一** - 初始值取播放设置音量（不再固定 60），任意画面调整同步全部画面，切换聚焦仅切换静音
- 🔁 **直播断流智能重连** - 直播 EOF/无响应时保持当前频道，在等待预算内（默认 30 秒，可调 5–120 秒）快速重试与探测恢复；点播/回看不受影响
- ✨ **界面与交互** - 设置对话框全面重设计；Tab 键媒体信息面板；窗口磁吸贴边；侧栏关闭时可从视频边缘缩放窗口；音量滑条与静音修复

[v1.1.33 更新说明 →](https://github.com/CGG888/SrcBox/releases/tag/v1.1.33) ｜ [v1.1.32 稳定版 →](https://github.com/CGG888/SrcBox/releases/tag/v1.1.32) ｜ [查看全部更新 →](https://github.com/CGG888/SrcBox/releases)

## 技术架构

| 层级 | 说明 |
|------|------|
| **UI 层** | WPF (ModernWpf) 现代化交互体验 |
| **架构层** | `Architecture/` 分层 (Application/Platform/Presentation) |
| **互操作层** | `MpvPlayer.cs` + `MpvPlayerEngineAdapter` 封装 libmpv |
| **服务层** | `M3UParser`、`EpgService`、`VodAggregator`、`DoubanClient`、`WebRemote`、`WebDAV` 等核心服务 |

## 快速开始

```powershell
# 编译
dotnet build

# 运行
dotnet run

# 测试
dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
```

## 官方文档

| 语言 | 链接 |
|------|------|
| 简体中文 | [srcbox.top](https://srcbox.top) |
| 繁体中文 | [srcbox.top/zh-TW](https://srcbox.top/zh-TW) |
| English | [srcbox.top/en](https://srcbox.top/en) |
| Русский | [srcbox.top/ru](https://srcbox.top/ru) |

## 隐私政策

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

本程序不会向其他联网系统传输任何信息，除非用户、安装者或操作者明确请求。以下说明具体的数据处理方式：

- 所有配置、播放列表、EPG 缓存、点播历史与跳过标记均存储在用户本地设备
- 网络请求仅用于访问用户自行配置的 M3U/EPG 源、采集站与豆瓣资料（可配置代理）、检查更新，以及局域网内的 Web 远程控制
- 项目不会将用户配置或观看数据上传到项目服务器；WebDAV 备份仅上传到用户自行配置的存储空间

## 代码签名政策（Code signing policy）

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

免费代码签名由 [SignPath.io](https://about.signpath.io) 提供，证书由 [SignPath Foundation](https://signpath.org) 颁发。

- **作者**：CGG888（Chao Luo），负责维护源代码
- **审核者**：CGG888（Chao Luo），负责审核外部贡献者的 Pull Request
- **批准者**：CGG888（Chao Luo），每次正式发布签名均需在 SignPath 中人工审核并批准
- 仅对由本仓库 GitHub Actions 构建的 SrcBox 应用程序与安装包签名；第三方组件保持原样，不使用本项目的 SignPath 配额签名
- 所有具有仓库或 SignPath 组织访问权限的项目成员均须在 GitHub 与 SignPath 启用多因素认证（MFA）

完整职责、签名范围和发布审批流程见 [Code signing policy](./CODE_SIGNING_POLICY.md) 与 [签名配置说明](./.signpath/README.md)。

## 截图预览

- 主界面  
  ![main](docs/screenshots/main.png)

- EPG 电子节目单  
  ![epg](docs/screenshots/epg.png)

- 频道浏览 · 轮转预览  
  ![browse-rotate](docs/screenshots/browse-rotate.png)

- 频道浏览 · 实时同看  
  ![browse-live](docs/screenshots/browse-live.png)

- 设置窗口  
  ![settings](docs/screenshots/settings.png)

- 发现局域网网关  
  ![discover](docs/screenshots/discover.png)

- 频道快照预览  
  ![videosnapshot](docs/screenshots/videosnapshot.png)

- Web 远程控制（标准遥控 · 深色 / 完整界面 · 深色）  
  ![remote-pad-dark](docs/screenshots/web-remote-pad-dark.png)
  ![remote-full-dark](docs/screenshots/web-remote-full-dark.png)

---

## 参与贡献

欢迎报告问题、改进文档、完善翻译或提交代码。参与前请阅读：

- [贡献指南](./CONTRIBUTING.md)：开发环境、编码约定、测试要求与 Pull Request 流程
- [行为准则](./CODE_OF_CONDUCT.md)：我们期待的社区行为与私密举报方式
- [安全政策](./SECURITY.md)：支持的版本、报告范围与安全的漏洞报告渠道

发现安全漏洞时请不要公开提交细节，按照安全政策私密报告。

---

## 开源许可

本项目基于 [MIT License](./LICENSE.txt) 开源，您可以自由使用、修改和分发，但需保留原始版权声明。

MIT License 仅适用于本项目自身代码，不构成对任何第三方视频、频道、数据或其他内容的授权；本项目不附带也不分发任何第三方内容。使用者应自行遵守所在地区法律法规及第三方服务条款。

## 致谢

感谢以下开源项目、工具与服务机构（完整第三方声明见 [THIRD-PARTY-NOTICES.txt](./THIRD-PARTY-NOTICES.txt)）：

- [libmpv](https://mpv.io/) - 强大的跨平台媒体播放引擎
- [ModernWpf](https://github.com/AngelSoyoso/ModernWpf) - WPF 现代化 UI 库
- [VitePress](https://vitepress.dev/) - 静态文档站点生成器
- [Downloader](https://github.com/bezzad/Downloader) - 多线程分段下载库（更新器使用）
- [SixLabors.ImageSharp](https://github.com/SixLabors/ImageSharp) - 纯托管 WebP 海报编解码
- [QRCoder](https://github.com/codebude/QRCoder) - 二维码生成（Web 远程控制）
- [Microsoft.Xaml.Behaviors.Wpf](https://github.com/microsoft/XamlBehaviorsWpf) - XAML 行为支持（频道预览浮层）
- [ManySpeech](https://github.com/manyeyes/ManySpeech) - 离线语音识别（AliParaformer）
- [Inno Setup](https://jrsoftware.org/isinfo.php) - Windows 安装包制作
- [rtp2httpd](https://github.com/stackia/rtp2httpd) - 频道快照预览所需的 HTTP 快照服务（可选）
- [OmniIPTV Engine](https://github.com/CGG888/OmniIPTV_Engine) - 局域网 IPTV 网关与播放列表服务（网关发现与导入，可选）
- [SignPath Foundation](https://signpath.org/) 与 [SignPath.io](https://about.signpath.io/) - 为开源项目提供代码签名证书与托管代码签名服务
