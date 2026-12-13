# SrcBox 点播采集资源坞 · 方案与原型（v4-vod）

> 本文只描述方案与原型，**未修改任何产品代码**。所有图片由 `index.html` 单页 demo 渲染（Edge headless，1440×1000 @2x）。

## 1. 结论先行

**推荐方案 A：底部「可收资源坞」+ 独立详情窗，抽屉式（方案 B）作为备选，可在设置里切换。**
理由一句话：直播区的三栏结构不动，只在中列视频区下方**新增一行高度可变的坞**（44px ↔ 316px），收起时等于一条工具条、展开时横向滚动的海报带；点开资源进**独立详情窗**，不进入视频区、不碰 mpv 宿主。

- **零影响**：中列 Grid 由 `2 行` 变 `3 行`（播放区 `*` / 资源坞 `Auto` / 传输栏 `Auto`），mpv 的 `WindowsFormsHost` 仍是同一 Grid 行同一宽高，不涉及 airspace 重排；`MpvPlayer` 只在"选中资源"时调用既有 `LoadFile`。
- **不内置站点**：设置里由用户添加 AppleCMS（JSON/XML）与 RSS 站点；不启用任何站点时资源坞**整体不出现**（`Visibility=Collapsed`），老用户无感。
- **播放侧**：只负责把"选中的第 N 集"交给现有播放器；线路失败按站点顺序回退，"在站点播放器页打开"走系统浏览器，不代理、不内置站点。

## 2. 需求拆解

| 需求 | 落地方式 |
|---|---|
| 支持采集协议 AppleCMS · JSON / XML / RSS | 站点适配层 4 个实现：`IptvJson`、`AppleCmsXml`、`AppleCmsRss`、`SmartM3u8`（多线路兼容） |
| 智能 M3U8 · Juliang 播放器 | 详情窗线路 tab 区分「智能线路（内置 mpv 直连 m3u8）」与「播放器页（浏览器打开）」 |
| 播放器下方显示资源、可搜索、可设主源 | 资源坞（方案 A）：搜索框 + 主源 chip + 源筛选 + 卡片带 |
| 不影响现有逻辑 | 新增 UI 行 + 独立窗口 + 独立服务；不重写 `MainShellViewModel` 的播放/EPG 流程 |
| 设置里加点播设置 | 设置窗口新增第 9 个分类「点播资源」：站点表、显示、播放三节 |
| 播放器不提供站点资源 | 不内置任何站点/JS 播放器；用户自加、自担责；失败只回退 |

## 3. 三方案对比

| 维度 | A 底部资源坞（推荐） | B 右侧抽屉「点播」tab | C 独立窗口 |
|---|---|---|---|
| 直播区影响 | 无（视频行变矮几像素） | 无 | 无 |
| 搜索手感 | 常驻输入框，输入即搜 | 需先切 tab | 弹窗打断 |
| 结果信息量 | 横向海报带 5–7 张，可滚 | 竖排 5–8 条，信息更全 | 最多（网格） |
| 与现有抽屉冲突 | 无 | 占用已拥挤的 6 个 tab | 无 |
| 实施成本 | 中（1 个新控件 + 1 行 Grid） | 低（塞进抽屉） | 中（新窗口） |
| 适合场景 | 边看直播边找片 | 看剧为主、屏幕窄 | 深度浏览 |

**取舍**：A 作主方案；`显示位置` 下拉里同时提供「右侧抽屉（点播 tab）」= 方案 B 的实现路径，实现同源（共用 `VodDockViewModel`），只是宿主容器不同。C 由详情窗覆盖。

## 4. 交互流程（状态机）

```
直播中 ──► 资源坞收起(44px, 默认)
   │ 点击坞 / Ctrl+F / 输入关键词
   ▼
资源坞展开(316px, 自动聚焦搜索) ──Esc/点收起──► 收起
   │ 点击卡片
   ▼
详情窗（独立窗口）── 选线路 / 选集 ──► 「播放第 NN 集」
   │                                      │
   │                              资源坞切成播放条(56px)
   ▼                                      ▼
关闭/返回直播 ──────────────────────► 回到直播，进度条复位
```

- **主源规则**：每个站点可勾「主源」；搜索结果按「主源优先 + 站点顺序」聚合，跨站同名条目合并为一组，卡片上标 `主源` / `N 源`；「仅显示主源」打开时只列主源站点结果。
- **记忆**：上次搜索词、上次展开态、上次排序写 `PlaybackSettings`；详情窗记住"上次看到第几集"。
- **键盘**：`Ctrl+F` 聚焦坞内搜索；`Esc` 先关详情窗、再收坞；`Enter` 播放首条。
- **播放中坞内不显示海报**，改为播放条：标题、线路、选集、下一集、返回直播；点「返回直播」恢复直播并复位。

## 5. 视觉规格

- 尺寸：坞收起 `44`；展开 `316`（`44 + 目录/筛选 72 + 卡片带 200`）；播放条 `56`；卡片 `118×148` 海报 + 文本块；详情窗 `1040×720`。
- 令牌（真实主题 `Resources/Colors.Dark.xaml`）：底 `#1F1F1F`、卡片 `#202020`、边框 `#555`、分隔 `#333`、主文字 `#EEE`、次文字 `#CCC`、主按钮 `#0078D7`、强调 `#35C759`、直播红 `#FF453A`。
- 层级：坞 = 一条细边顶边 + 深一档背景（`#1B1B1B`），与视频区之间用 1px `#333` 分隔，不做阴影，避免抢视频。
- 可读性：卡片文字两行截断；质量角标左上；主源/源数用小徽标；底部一句合规说明（13px 灰）。

## 6. 数据模型（建议，存 `settings.json` 或独立 `vod-sites.json`）

```jsonc
// VodSite
{
  "id": "juliang-main",
  "name": "巨量资源站",
  "api": "https://api.juliang.live/api/provide/vod",
  "format": "json",            // json | xml | rss
  "enabled": true,
  "primary": true,
  "order": 0,
  "timeoutSeconds": 8,
  "playMode": "smartM3u8",     // smartM3u8 | playerPage
  "headers": { "User-Agent": "SrcBox/1.x" }
}

// VodItem（聚合后）
{
  "key": "三体|2023",          // 归一化合并键
  "title": "三体", "year": 2023, "type": "剧集", "poster": "https://…",
  "sources": [
    { "siteId": "juliang-main", "vodId": "12887", "episodes": 30, "primary": true,
      "lines": [{ "name": "智能线路", "kind": "m3u8" }] }
  ]
}

// VodPlayTarget（播放器只吃这个）
{ "siteId": "juliang-main", "vodId": "12887", "line": "智能线路", "episode": 5, "url": "https://…/index.m3u8" }
```

## 7. 服务与 UI 分层

| 层 | 新增/改动 | 职责 |
|---|---|---|
| `Services/Vod/IVodProvider.cs` | 新增 | `SearchAsync(keyword, ct)` / `GetDetailAsync(vodId)` / `ResolveEpisodeAsync(vodId, line, ep)` |
| `Services/Vod/AppleCmsProvider.cs` | 新增 | JSON/XML 解析、字段映射、错误归一 |
| `Services/Vod/VodAggregator.cs` | 新增 | 并发搜索（每站 `8s` 超时）、合并同名、主源置顶、结果缓存（内存 + 可选磁盘 TTL 6h） |
| `Services/Vod/VodPlaybackCoordinator.cs` | 新增 | 解析 m3u8 → 交给现有播放链路；失败按顺序回退下一站点；记录"上次看到第几集" |
| `Architecture/Presentation/Mvvm/Vod/VodDockViewModel.cs` | 新增 | 坞状态（收起/展开/播放）、搜索、结果、选中项、主源筛选 |
| `Views/Vod/VodDockView.xaml` | 新增 | 44/316/56 三态坞（`Grid` 行内含 `Expander` 逻辑，或单控件三模板） |
| `Windows/VodDetailWindow.xaml` | 新增 | 详情：海报、来源 tab、线路、选集网格、CTA |
| `Settings/VodSettingsViewModel.cs` + `Controls/VodSiteEditor.xaml` | 新增 | 站点增删改、上移下移、测试连接、导入导出 |
| `MainWindow.xaml:776` 附近 | **改 1 处** | 中列 Grid 增加 `RowDefinition Height="Auto"` 与 `VodDockView` 一行 |
| `MpvPlayer.cs` | **仅必要时** | 若部分源需 `Referer/User-Agent`，加 `SetOptionString("http-header-fields", …)` 一次性调用点 |

**关键：`MainShellViewModel` 不改播放主流程**；坞只暴露 `PlayRequested(VodPlayTarget)` 事件，由 `MainWindow` 转给现有 `PlayUrl(string)`/`MpvPlayer.LoadFile`（与频道点击同一条链路）。返回直播复用现有 stop + `LoadChannels` 当前频道逻辑。

## 8. Juliang / AppleCMS 适配要点

- **接入**：`api/provide/vod` 支持 `ac=list`（列表/搜索，返回 `vod_id/vod_name/vod_pic/vod_remarks`）与 `ac=detail&ids=`（详情/剧集）；`?wd=` 关键字；`pg=` 分页；`t=` 分类。以站点实际返回为准，字段做"缺省容忍"。
- **格式**：同一 URL 可能返回 JSON 或 XML（取决于站点），加 `&at=json`/`&at=xml` 强制；RSS 站用 `<item>` + `<enclosure>`。
- **智能 M3U8**：juliang 类站点在播放器页动态生成带防盗链的 m3u8（`_play?<vodId>-<sid>-<nid>.html`）。存在两种模式：
  1. **直连**：详情接口能直接给出 `https://…/index.m3u8` → `mpv.LoadFile(url)` 即可；
  2. **播放器页**：只给网页 → 默认 `Process.Start(浏览器)`，避免逆向、避免内置站点逻辑（合规 + 维护成本低）。
- **失败回退**：线路/站点失败 → 下一个源；连续 3 个失败提示"该资源暂不可用"；不重试到死循环。
- **边界**：不做转码、不缓存媒体、不代理 m3u8；仅在本地缓存"资源元数据"；用户自担使用责任（设置页底部与资源坞底部各一句声明）。

## 9. 对现有逻辑的零影响分析

1. **布局**：只在中列 `Grid` 加一行；`WindowsFormsHost` 所在行仍 `*`，mpv 渲染区域宽高不变（收起态仅视频行少 44px，可接受；`默认展开=关` 时用户几乎无感）。
2. **播放**：复用 `LoadFile` / 现有 `PlayUrl`；`返回直播` 走现有"停止 + 重载当前频道"，`MpvPlayer.SwitchToPrefetchedNext` 已存在，点播"下一集"可复用同一预取机制。
3. **EPG / 频道 / 录制 / 收藏**：不触碰；坞的可见性由"启用点播资源坞 + 至少 1 站点启用"两个开关决定，默认关（老配置升级后不出现）。
4. **设置**：`PlaybackSettings` 新增 `VodSettings` 段（`VodEnabled`、`VodPosition`（bottom/drawer）、`VodPrimarySiteId`、`VodOnlyPrimary`、`VodPageSize`、`VodAutoExpand`、`VodSort`、`VodSites[]`），JSON 反序列化缺省即默认值 → 旧配置无需迁移。
5. **i18n**：新增 key 走 4 个语言文件（见 §12），不写死中文。
6. **合规**：不内置站点/不内置播放器 JS，仅聚合用户站点元数据；页面不显示"线路破解"等字样。

## 10. 风险与对策

| 风险 | 对策 |
|---|---|
| 站点接口变动/失效 | 适配层字段容忍 + 「测试连接」按钮 + 单站点禁用 |
| 防盗链（403） | 优先直连；失败走"播放器页打开"；必要时 `http-header-fields` |
| 搜索结果噪音（同名不同片） | 合并键 `标题+年份`，并在详情窗列"来源"让用户选 |
| 展开坞抢空间 | 默认收起；`316` 为上限；窗口 <1100px 自动切 220px 迷你条 |
| 版权/合规 | 不内置、不代理、不缓存媒体；首次启用弹出一次声明 |
| 性能 | 并发搜索 + `8s` 超时 + 结果缓存；输入 300ms 防抖 |

## 11. 分期计划

- **Phase 0（1–2 天）**：`VodSite` 模型 + 设置表（增删改/上移下移/测试）+ 4 语言 key；资源坞 `Collapsed`。
- **Phase 1（2–3 天）**：JSON 适配 + 聚合搜索 + 资源坞三态 UI + 主源逻辑。
- **Phase 2（2 天）**：详情窗（来源/线路/选集）+ 播放链路 + 返回直播 + 上次播放记忆。
- **Phase 3（1–2 天）**：XML/RSS 适配、失败回退、抽屉备选位置、性能与打磨。

**验收**：不启用站点时主界面与 v1.1.22 完全一致；启用 1 个 JSON 站点可搜到结果、可播放、可返回直播；关闭全部站点后坞消失；老 `settings.json` 升级无异常；4 语言无缺键。

## 12. i18n key（新增，4 文件同步）

`Vod_DockTitle`、`Vod_SearchPlaceholder`、`Vod_PrimarySource`、`Vod_OnlyPrimary`、`Vod_AllSources`、`Vod_ResultsCount`、`Vod_SortLatest`、`Vod_Collapse`、`Vod_Expand`、`Vod_SettingsTitle`、`Vod_Sites_Section`、`Vod_Site_Add`、`Vod_Site_Import`、`Vod_Site_Export`、`Vod_Site_Test`、`Vod_Site_TestOk`、`Vod_Site_TestFail`、`Vod_Site_NoSiteHint`、`Vod_Display_Section`、`Vod_EnableDock`、`Vod_Position`、`Vod_PositionBottom`、`Vod_PositionDrawer`、`Vod_PageSize`、`Vod_AutoExpand`、`Vod_Playback_Section`、`Vod_DefaultPlayMode`、`Vod_PlayModeSmart`、`Vod_PlayModePage`、`Vod_Fallback`、`Vod_Timeout`、`Vod_Detail_Title`、`Vod_Detail_Sources`、`Vod_Detail_Lines`、`Vod_Detail_Episodes`、`Vod_Detail_PlayEp`、`Vod_Detail_OpenInSite`、`Vod_Detail_Favorite`、`Vod_Playing`、`Vod_BackToLive`、`Vod_NextEp`、`Vod_Compliance_Note`。

## 13. 原型文件与截图

| 文件 | 内容 |
|---|---|
| `index.html` + `style.css` + `demo.js` | 单 shell 六场景 demo（`?scene=live-collapsed` 等），可交互但数据为 mock |
| `shoot.ps1` | Edge headless 批量截图（1440×1000 @2x） |
| `01-live-dock-collapsed.png` | 直播 + 收起态 44px 坞 |
| `02-live-dock-expanded.png` | 搜索"星际"后的展开态 + 海报带 |
| `03-vod-detail.png` | 详情窗（来源/线路/选集） |
| `04-vod-playing.png` | 点播播放中（坞变播放条、传输栏点播模式） |
| `05-settings-vod.png` | 设置 → 点播资源 |
| `06-drawer-vod-tab.png` | 备选方案 B：右侧抽屉「点播」tab |
| `gallery.html` | 六张图 + 说明的预览页（双击即看） |

打开方式：`ui-proposals/v4-vod/gallery.html`；或 `index.html?scene=…` 动态看。
