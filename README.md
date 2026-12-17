# 源匣（SrcBox）（Windows / WPF）

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](./LICENSE.txt)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows-0078D6)](https://www.microsoft.com/windows)
[![Version](https://img.shields.io/github/v/release/CGG888/SrcBox?display_name=tag&color=58a6ff)](https://github.com/CGG888/SrcBox/releases/latest)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](http://makeapullrequest.com)

[English](./README_EN.md) | [中文](./README.md)

**源匣（SrcBox）** 是一款专为 Windows 平台打造的高性能、现代化 IPTV 播放器。基于 **libmpv** 播放内核，结合 **WPF** 现代化界面，支持 M3U 播放列表、EPG 电子节目单、时移回看、预约录制、多屏播放、Web 远程控制，并提供点播资源聚合、豆瓣资料与分类榜单等增强功能。

[⬇️ 下载最新版本](https://github.com/CGG888/SrcBox/releases) | [📖 官方文档](https://srcbox.top) | [🐛 问题反馈](https://github.com/CGG888/SrcBox/issues)

---

> **免责声明**：
> 本页面展示的所有视频、截图及演示画面仅作**功能展示用途**，并非实际可播放或可用的媒体资源。**本项目不提供任何 m3u 播放列表文件及其中包含的频道数据，也不内置、不提供任何点播采集站或影视资源**，亦不对第三方数据源负责。请遵守当地法律法规，使用合法播放源。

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
| 🎬 **点播资源聚合** | 聚合 AppleCMS 采集站（JSON / XML）搜索、分类与观看历史，支持底部面板/右侧抽屉与分页加载更多 |
| 📚 **豆瓣资料与代理** | 评分、类型、地区、导演、演员与简介自动补全；豆瓣数据/图片代理可配置，图片失败自动回退原图 |
| 🗂️ **分类、榜单与 TOP250** | 一级分类：电影/电视剧/综艺/动漫/纪录片/短剧/排行榜；二级分类动态筛选；排行榜包含豆瓣电影 TOP250 |
| 🕘 **点播历史与倍速** | 观看历史海报卡片、续播进度；点播 0.5x–5.0x 倍速；按剧集保存跳过片头/片尾（直播禁用倍速） |
| 🌐 **多语言界面** | 简体中文 / 繁體中文 / English / Русский |

## 系统需求 & 快捷键

| 系统需求 | |
|:---:|------|
| **操作系统** | Windows 10 / 11 (x64) |
| **运行环境** | .NET 8 Desktop Runtime（安装包已内置；源码构建需要 .NET 8.0 SDK） |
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

在「设置 → 点播」中启用点播并自行添加 AppleCMS 采集站（JSON / XML 接口）后，可在播放器底部或右侧抽屉浏览点播资源：

- **两种布局**：底部点播面板与右侧抽屉，共用「点播资源」展开状态；进入点播时自动收起节目指南与频道列表
- **搜索与分类**：跨采集站聚合搜索、去重与分页加载更多；支持一级分类与二级分类筛选（随采集站实际分类动态合并）
- **排行榜**：一级分类「排行榜」的二级目录包含豆瓣电影 TOP250（最多 250 部，分页加载，点击卡片只会跳转到搜索并在已添加站点中检索片名，不会自动打开播放源）
- **豆瓣资料**：评分徽标、类型、地区、导演、演员与简介；来源没有简介时回退到采集站描述
- **代理设置**：豆瓣数据代理与图片代理仅支持直连（默认）或用户自定义代理；自定义代理流量会经过第三方服务器；图片代理失败自动回退原图
- **观看历史**：以海报卡片展示观看进度、集数、更新日期与简介，可继续播放；历史记录本地持久化
- **倍速与跳过**：点播支持 0.5x–5.0x 倍速；可在倍速菜单中开关「跳过片头片尾」、设为片头/设为片尾或清除，按剧集保存
- **风险须知与默认行为**：点播默认关闭，启用前必须阅读并确认风险须知；启用后默认使用「浏览器打开站点播放页」，内置直链播放（mpv 解析 m3u8）需用户主动选择，自动连播与空搜索展示主站最新资源默认关闭；采集站由用户自行配置，本项目不内置、不提供、不推荐任何采集站。RSS 采集站暂不支持

## 最近更新 (v1.1.24)

- 🎬 **点播布局重构** - 点播资源面板移到进度条下方，自动伸缩窗口高度；「点播资源」按钮移到切换源旁；底部面板与右侧抽屉统一交互，进入点播自动收起两侧列表
- 📚 **豆瓣评分与资料** - 修复搜索结果和分类页豆瓣评分不显示；补齐简介、类型、地区、导演、演员与海报；新增数据/图片代理设置
- 🗂️ **分类与榜单** - 一级分类调整为电影/电视剧/综艺/动漫/纪录片/短剧/排行榜；新增二级分类筛选与豆瓣电影 TOP250
- 🔁 **分页加载更多** - 搜索与分类均支持分页加载更多并显示已加载数量；切换页签、站点、分类时自动复位滚动位置
- 🕘 **观看历史卡片化** - 历史改为横向海报卡片，完整海报比例显示、卡片高度统一并整体贴底；右侧卡片新增简介
- 🎞️ **播放信息与浮层** - 标题栏中央与视频顶部浮层显示播放类型、名称、集数/节目与来源；浮层可设置定时隐藏、始终显示、始终隐藏
- ⏩ **倍速与跳过片头片尾** - 点播支持 0.5x–5.0x 倍速，跳过片头/片尾按剧集保存；直播模式保持禁用倍速

[v1.1.24 更新说明 →](https://srcbox.top/releases/v1.1.24) ｜ [查看全部更新 →](https://github.com/CGG888/SrcBox/releases)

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

## 隐私与安全

- 所有配置、播放列表、EPG 缓存、点播历史与跳过标记均存储在用户本地设备
- 网络请求仅用于访问用户自行配置的 M3U/EPG 源、采集站与豆瓣资料（可配置代理）、检查更新，以及局域网内的 Web 远程控制
- 项目不会将用户配置或观看数据上传到项目服务器；WebDAV 备份仅上传到用户自行配置的存储空间

## 截图预览

- 主界面  
  ![main](docs/screenshots/main.png)

- 多屏播放  
  ![multi-screen](docs/screenshots/multiscreen.png)

- 设置窗口  
  ![settings](docs/screenshots/settings.png)

- Web 远程控制（标准遥控 · 深色 / 完整界面 · 深色）  
  ![remote-pad-dark](docs/screenshots/web-remote-pad-dark.png)
  ![remote-full-dark](docs/screenshots/web-remote-full-dark.png)

---

## 开源许可

本项目基于 [MIT License](./LICENSE.txt) 开源，您可以自由使用、修改和分发，但需保留原始版权声明。

## 致谢

感谢以下开源项目与工具（完整第三方声明见 [THIRD-PARTY-NOTICES.txt](./THIRD-PARTY-NOTICES.txt)）：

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
