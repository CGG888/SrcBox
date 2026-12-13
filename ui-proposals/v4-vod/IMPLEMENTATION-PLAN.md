# 点播采集资源坞 · 分步实施计划（待确认）

> 状态：**计划草案，未动任何产品代码**。确认后按 Phase 0 → 4 顺序落地，每阶段结束编译 + 测试 + 提交。
> 总工期估算：5 个阶段约 9–10 个工作日（不含真实站点长时间联调）。

## 0. 实施原则（硬约束）

1. **旧配置零迁移**：`VodSettings` 为可空/带默认值对象，旧 `user_settings.json` 反序列化后 `Vod = null` 也能跑；读取处统一 `AppSettings.Current.Vod ??= new VodSettings()`。
2. **默认不打扰**：`VodEnabled = false`、`VodAutoExpand = false`。未启用任何站点时 `VodDockView.Visibility = Collapsed`，主界面与 v1.1.22 像素级一致。
3. **不新增 `PlaybackMode`**：点播复用既有 `PlaybackMode.LocalFile`（枚举已存在）与 `StartLocalFilePlayback` 事件；不改传输栏/浮层/菜单里的任何 `switch (PlaybackMode)`。
4. **不碰 mpv 初始化**：不修改 `MpvPlayer.Initialize()` 的属性集合；点播只是调用既有 `LoadFile`/`Stop`。
5. **每阶段可独立回滚**：站点模型、适配层、坞 UI、详情窗、抽屉是 5 个可分别撤掉的部分；`VodEnabled=false` 即整体关闭。
6. **提交规范**：每阶段一个 commit（英文 `feat(vod): …`），main 分支；编译成功后才提交（AGENTS.md）。

## 1. 代码插入点（已核对）

| 位置 | 现状 | 计划 |
|---|---|---|
| `MainWindow.xaml:391-402` | 根 Grid：3 行（标题 `Auto` / 内容 `*` / 底栏 `Auto`）× 3 列（EPG / 中列 / 抽屉） | **不改根 Grid** |
| `MainWindow.xaml:775` | `Grid x:Name="VideoArea" Grid.Row="1" Grid.Column="1"`，内含 `WindowsFormsHost x:Name="VideoHost"`（:776） | 外面**新增一层** `Grid x:Name="CenterColumn" Grid.Row="1" Grid.Column="1"`，Row0=`*` 放原 `VideoArea`，Row1=`Auto` 放 `VodDockView`（默认 Collapsed） |
| `Windows/Settings/SettingsWindow.xaml:211/284/327/380/550/585/596/852` | 8 个 `TabItem`（应用/视频/声音/播放/频道/录制/网络/Web 遥控） | 在「录制」与「网络」之间插入第 9 个 `TabItem x:Name="TabVod"` |
| `Architecture/Application/Settings/PlaybackSettings.cs:193` | `class PlaybackSettings`；配置块在 `:257-264`（`Epg/Logo/Replay/Timeshift/HttpHeaders/TimeOverride/WebDav`） | 加 `public VodSettings Vod { get; set; } = new();` |
| `Architecture/Presentation/Mvvm/Settings/SettingsSaveCoordinatorViewModel.cs:25` | `BuildSettings(...)` **new 一个全新 `PlaybackSettings`**，逐项拷贝 | 加 `settings.Vod = _vodForm.BuildSaveConfig()`；否则保存后站点丢失 |
| `Architecture/Presentation/View/MainWindowSettingsManager.cs:70` | `ApplySettings` **逐字段**回写给 `AppSettings.Current`（:100-127…） | 加 `AppSettings.Current.Vod = settings.Vod?.Clone() ?? new VodSettings();`（深拷贝，避免共享引用） |
| `MainWindowChannelPlaybackActionsViewModel.cs:71` | `PlayChannel(ch, …)` 直播路径 | 「返回直播」直接 `PlayChannel(_shell.CurrentChannel)`，不新写直播逻辑 |
| `MainWindowPlaybackStatusOverlaySyncActionsViewModel.cs:8-16` | `PlaybackMode` 枚举，`LocalFile = 4` | **不改枚举** |
| 同上 `:58` | `StartLocalFilePlayback(string SourceUrl)` 记录 | 点播播放时 `DispatchPlaybackEvent(new StartLocalFilePlayback(url))`（当前无人派发，可安全复用） |
| 同上 `:108-116` | 该事件 → `Mode = LocalFile, IsPlaying = true` | 直接复用 |

**已知陷阱（来自 `tasks/lessons.md`）**：设置项必须同时出现在 **`PlaybackSettings` / `BuildSettings` / `ApplySettings` 三处**，漏一处就是「保存后不生效」；`SettingsWindow.xaml.cs` 同类载入代码可能有两处，改前先 `grep` 全部载入点。

## 2. 阶段划分

### Phase 0 · 数据模型 + 设置页骨架（1.5 天）

**目标**：能把采集站填进设置、重启后仍在，且主界面完全不变。

步骤：

1. 新增 `Services/Vod/VodModels.cs`：
   - `VodSettings`（`Enabled`、`DockPosition`（Bottom/Drawer）、`PrimarySiteId`、`OnlyPrimary`、`PageSize=20`、`AutoExpand`、`Sort`（Latest/Relevance）、`DefaultPlayMode`（SmartM3u8/PlayerPage）、`FallbackEnabled=true`、`TimeoutSeconds=8`、`Sites: List<VodSite>`）
   - `VodSite`（`Id`、`Name`、`Api`、`Format`（Json/Xml/Rss）、`Enabled`、`Primary`、`Order`、`Headers`）
   - 枚举全部用 `enum`，JSON 里以数字/字符串均可（`JsonStringEnumConverter` 视现有序列化选项而定，保持与项目一致）。
2. `PlaybackSettings.cs` 增加 `Vod` 属性；`Clone()` 若存在则同步深拷贝（检查 `PlaybackSettings` 是否已有 `Clone`/`CopyFrom`，没有就用 `JsonSerializer` 深拷贝）。
3. `SettingsSaveCoordinatorViewModel.BuildSettings` + `MainWindowSettingsManager.ApplySettings` 两处接线（见上表）。
4. 新增 `Architecture/Presentation/Mvvm/Settings/SettingsVodFormState.cs` 与 `SettingsVodViewModel.cs`（`LoadFrom(VodSettings)` / `BuildSaveConfig()` / `TestSiteAsync(VodSite)`）。
5. `SettingsWindow.xaml` 插入 `TabVod`，内容三节：
   - 采集站：`DataGrid`（启用、名称、接口、协议、主源、排序按钮、测试、编辑、删除）+「添加采集站」「从剪贴板导入」「导出配置」；
   - 显示：启用资源坞、显示位置、每页条数、默认展开、仅显示主源、结果排序；
   - 播放：默认播放方式、线路失败自动切源、请求超时、播放器页打开方式；
   - 底部合规声明（`TextBlock`，`TextWrapping=Wrap`）。
6. `SettingsWindow.xaml.cs`：`LoadSettings()` 填入 `TabVod` 控件；保存路径收集；`grep -n "LoadSettings\|ApplySettings" SettingsWindow.xaml.cs` 确认两处载入点都覆盖。
7. i18n：4 个 `Resources/Strings.*.xaml` 加 `UI_TabVod` + `Vod_Settings_*` 约 18 个键（先加本阶段用到的）。
8. 「测试」按钮：`GET {api}?ac=list&pg=1`，8s 超时，成功显示「已连接（示例：<首条片名>）」，失败显示 HTTP 状态/异常摘要；用共享 `HttpClientService.Instance.Client`（不 new HttpClient）。

**验证**：
- `dotnet build` 0 error；
- 设置页加 3 个站点 → 保存 → 关掉重开 → 仍在；
- 用编辑器打开 `output/user_settings.json`（`PlaybackSettings.FileName`，位于 exe 目录）确认含 `"Vod": { ... }`；
- 删除 `Vod` 字段模拟旧配置 → 启动不崩、设置页为空；
- 主界面截图与改动前逐像素对比（收起态不存在）。

**提交**：`feat(vod): add VOD site settings model and settings tab`

---

### Phase 1 · 采集适配层 + 聚合搜索（2.5 天，无 UI）

**目标**：给一个站点 URL，能稳定返回结构化结果；多站结果合并、主源优先。

步骤：

1. `Services/Vod/IVodProvider.cs`：`SearchAsync(VodSite, string keyword, CancellationToken)`、`GetDetailAsync(VodSite, string vodId, CancellationToken)`、`ResolveAsync(VodSite, VodDetail, line, episode)`。
2. `Services/Vod/AppleCmsJsonProvider.cs`：
   - 搜索：`?ac=videolist&wd={kw}&pg=1`（失败回退 `?ac=list`）；
   - 详情：`?ac=detail&ids={id}`；
   - 字段容错：`vod_id`/`vod_name`/`vod_pic`/`vod_year`/`vod_remarks`/`vod_play_from`/`vod_play_url`，数字可能是字符串、"集数"从 `vod_play_url` 的 `#` 分段数推断；
   - `vod_play_url` 形如 `第01集$https://…/index.m3u8#第02集$…`，按 `#` 拆集、`$` 拆名/地址；缺失则 `第N集`；
   - HTML 实体/标签清理（`WebUtility.HtmlDecode` + 简单去标签），海报 URL 相对路径补全。
3. `Services/Vod/AppleCmsXmlProvider.cs`：同协议 XML（`XDocument`，节点名大小写不敏感）；返回结构统一到 `VodItem`。
4. `Services/Vod/VodAggregator.cs`：
   - `Task.WhenAll` 并发、每站 `TimeoutSeconds`（默认 8s）`CancellationTokenSource`；
   - 结果缓存：内存 `ConcurrentDictionary<(siteId, keyword), (DateTime, List<VodItem>)>` TTL 10 分钟；
   - 合并键：`Normalize(title)+"|"+year`（全角转半角、去空格、去「（国语）」等后缀可后置）；
   - 排序：主源站结果优先 → 站点 `Order` → 站内原始顺序；`OnlyPrimary` 时过滤；
   - 每站结果状态（成功/超时/HTTP 错误）随结果返回，供 UI 提示「3 个源中 1 个超时」。
5. `Services/Vod/VodUrlResolver.cs`：根据 `Format`/`PlayMode` 产出 `VodPlayTarget { SiteId, VodId, Line, Episode, Url, IsPlayerPage }`；直链失败/无直链 → `IsPlayerPage=true` 并给播放器页地址（`{api 域名}/_play?...` 或详情页 URL，按站点返回的 `vod_play_url` 形态决定）。
6. 单测（`Tests/Vod/`）：
   - `AppleCmsJsonParserTests`：真实脱敏 JSON 片段（含数字字符串、空字段、XML 站点返回 JSON 的情况）；
   - `AppleCmsXmlParserTests`：XML 片段；
   - `VodAggregatorTests`：两站并发、同名合并、主源排序、超时站不拖垮整体（用 stub `IVodProvider`）；
   - `VodUrlResolverTests`：`vod_play_url` 三种形态（直链 / 播放器页 / 空）。
   - 全部离线，不请求真实站点。
7. 站点自检：设置页「测试」按钮升级为「搜索关键词『测试』并显示首条结果」（仍属 P1）。

**验证**：`dotnet test .\Tests\LibmpvIptvClient.Tests.csproj` 全绿；手工用 1 个真实 JSON 站点搜索「星际」，结果数 > 0，日志（`Diagnostics.Logger`）单站耗时 < 2s。

**提交**：`feat(vod): add AppleCMS JSON/XML providers and search aggregation`

---

### Phase 2 · 底部资源坞 UI（2 天）

**目标**：直播界面出现 44px 工具条，可展开搜索、可收回，不影响播放。

步骤：

1. 新增 `Architecture/Presentation/Mvvm/MainWindow/VodDockViewModel.cs`：
   - 状态：`IsExpanded`、`IsPlayingVod`、`Keyword`、`IsSearching`、`Results`（`ObservableCollection<VodItem>`）、`SiteFilters`、`SelectedSiteId`、`OnlyPrimary`、`StatusText`；
   - 行为：`ToggleExpand`、`SearchAsync`（300ms 防抖、`CancellationToken` 取消上一次）、`OpenDetail(VodItem)`（发事件，P3 接窗口）、`Collapse`；
   - 持久化：`IsExpanded`/`Keyword` 不写盘（会话级）；`VodSettings` 只读。
2. 新增 `Controls/Vod/VodDockView.xaml(.cs)`：三态模板
   - `Collapsed`：44px 行（图标 + 「点播资源」+ 搜索框 + 主源 chip + 「N 个采集站」+ 展开）；
   - `Expanded`：316px（筛选 chips + 结果 `ScrollViewer HorizontalScrollBarVisibility="Auto"` + 卡片 `DataTemplate`，海报占位为渐变色 + 质量角标 + 标题/年份/类型/徽标 + hover 播放/详情）+ 底部合规行 + 「管理采集站」；
   - 无结果/搜索中/全部站点失败 三个空态。
3. `MainWindow.xaml`：按 §1 包裹 `CenterColumn`，加 `VodDockView`，`Visibility` 绑定 `VodDock.IsVisible`（= `Vod.Enabled && 有启用站点 && 任意时候`）。
4. `MainShellViewModel`：只加一个 `public VodDockViewModel VodDock { get; }` 与构造；不碰播放字段。
5. `MainWindow` 初始化：若 `Vod.Enabled` 为 true，首次启动后异步预取「最近」列表（空关键词返回站点最新，AppleCMS 支持 `ac=list`），失败静默。
6. 资源坞与快捷键：`Ctrl+F` 聚焦搜索（在 `MainWindowShortcutAction` 加一项，`ResolveAction()` + `ExecuteAction()`，见 AGENTS.md），`Esc` 收起（仅当焦点在坞内，避免抢全屏 Esc）。
7. 4 语言 i18n：`Vod_Dock_*` 约 15 键。

**验证**：
- 坞收起时：直播播放、切台、EPG、抽屉、全屏均无变化；窗口缩到 1000×700 时坞不挤压视频（`MinHeight` 保护，宽度 < 1100 时卡片区横向滚动即可）；
- 展开 → 搜索 → 收起 → 再展开，关键词保留；
- 关闭全部站点 → 坞消失；
- 鼠标滚轮在坞内滚动结果、在视频区仍调音量（handlers 不串）。

**提交**：`feat(vod): add collapsible VOD dock with aggregated search`

---

### Phase 3 · 详情窗 + 点播播放（2 天）

**目标**：点卡片 → 详情窗 → 选线路/选集 → 播放 → 返回直播。

步骤：

1. 新增 `Windows/Dialogs/VodDetailWindow.xaml(.cs)`：
   - 布局按原型：海报 + 标题/评分/类型/简介/导演演员 + 来源 tab（每站点一个）+ 线路 chips（智能线路/备用/播放器页）+ 选集网格（`UniformGrid Columns=15`，`IsChecked` 单选用 `ListBox`）+ CTA；
   - 数据来自 `VodAggregator.GetDetailAsync`（打开时预取主源详情，其余 tab 懒加载）；
   - 「上次看到第 N 集」：`VodResumeStore`（新文件 `Services/Vod/VodResumeStore.cs`，JSON 存 exe 目录 `vod_resume.json`，key = `siteId|vodId`）。
2. 新增 `Services/Vod/VodPlaybackCoordinator.cs`：
   - `PlayAsync(VodPlayTarget target)`：
     - `IsPlayerPage` → `Process.Start(new ProcessStartInfo(url){UseShellExecute=true})`，不播放；
     - 直链 → `_shell.PlayerEngine.LoadFile(url)` + `_shell.DispatchPlaybackEvent(new StartLocalFilePlayback(url))`（复用 `LocalFile` 态，进度条/暂停/seek 全部现成）；
     - 失败（首帧 5s 未出/`LoadFile` 异常）→ 按「同线路下一集不切站、线路失败切下一站」策略回退最多 3 次；每次 `Logger.Warn` 站点+集数+原因。
   - `PlayNextEpisode()`：优先 `PlayerEngine.LoadWithPrefetch` 既有预取接口（`LoadWithPrefetch(url, nextUrl)` 已存在）。
3. 坞播放条：`VodDockViewModel.IsPlayingVod = true` 时显示 56px 条（标题/线路/选集/下一集/返回直播），点击「选集」重新打开详情窗定位当前集。
4. 返回直播：`_shell.DispatchPlaybackEvent(new StopPlayback(false))` + `PlayChannel(_shell.CurrentChannel)`（若 `CurrentChannel` 为空则只停）；`IsPlayingVod=false`。
5. 详情窗 CTA「在站点播放器打开」→ 系统浏览器；「加入收藏」首版**隐藏**（等确认，见 §6）。
6. 4 语言 i18n：`Vod_Detail_*` 约 15 键。

**验证**：
- 手工：1 个 JSON 站点 → 搜索 → 详情 → 播放第 5 集 → 进度条可拖、暂停/继续、下一集、切线路、返回直播；
- 直播中打开点播，返回后直播恢复到原频道且 EPG 正常；
- 失败注入：把某线路 URL 改错 → 依次回退，3 次失败后 toast「该资源暂不可用」，不卡死 UI；
- 播放中关闭详情窗不影响播放；播放中再点另一部 → 正确替换。

**提交**：`feat(vod): add detail window and VOD playback with line fallback`

---

### Phase 4 · 抽屉备选 + RSS + 打磨（1.5 天）

**目标**：`显示位置=右侧抽屉` 可用；补 RSS；性能与体验收尾。

步骤：

1. `Vod.Enabled` 下 `DockPosition=Drawer`：坞 `Collapsed`，`Drawer` 增加「点播」tab（`MainWindow.xaml` 抽屉区域）内嵌 `VodResultsView`（竖排列表，复用同一 VM/服务）。
2. `Services/Vod/VodRssProvider.cs`：解析 `<item>`（`title/link/pubDate/enclosure`），转为单集 `VodItem`；站点格式选 RSS 时启用。
3. 搜索性能：首次输入预取、结果缓存命中日志、并发上限（默认 4 站同时）。
4. 坞/详情窗细节：海报加载失败占位、长标题两行截断、DPI 缩放 125%/150% 检查、深色/浅色主题对比。
5. 日志与诊断：`[Vod] site=… kw=… took=…ms count=…`（Info）、失败（Warn、脱敏 URL）；设置页「导出配置」产出 JSON（不含用户隐私）。
6. 文档：`docs/` 用户指南新增「点播资源坞」一页（4 语言），`README` 更新；版本号如需发版再动 `csproj`+`setup.iss`（**发版才改**）。
7. 4 语言剩余键补齐；跑一次全量语言切换检查。

**验证**：全量回归（见 §5 验收矩阵）+ 抽屉模式手工 + RSS 站点搜索。

**提交**：`feat(vod): add drawer layout, RSS provider and polish`

## 3. 数据结构（最终形态）

```jsonc
"Vod": {
  "Enabled": false,
  "DockPosition": "Bottom",
  "PrimarySiteId": "",
  "OnlyPrimary": false,
  "PageSize": 20,
  "AutoExpand": false,
  "Sort": "Latest",
  "DefaultPlayMode": "SmartM3u8",
  "FallbackEnabled": true,
  "TimeoutSeconds": 8,
  "Sites": [
    { "Id": "s1", "Name": "巨量资源站", "Api": "https://api.juliang.live/api/provide/vod",
      "Format": "Json", "Enabled": true, "Primary": true, "Order": 0 }
  ]
}
```

## 4. 测试与验证命令

```powershell
dotnet build
dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
```

- 应用正在运行导致 `bin\Debug` 被锁时：`dotnet test .\Tests\LibmpvIptvClient.Tests.csproj -p:OutputPath="$env:TEMP\srcbox-verify" -p:UseAppHost=false`，跑完删除 `$env:TEMP\srcbox-verify`，**不要**把输出目录放进仓库（会污染 XAML 通配）。
- 手工验收矩阵（每阶段跑与本阶段相关的行）：

| # | 场景 | 期望 |
|---|---|---|
| 1 | 未启用点播（旧配置） | 主界面与 1.1.22 一致，无坞 |
| 2 | 启用 1 站、搜索「星际」 | 结果 > 0，主源置顶 |
| 3 | 展开/收起/关键词保留 | 状态正确，视频区不重叠 |
| 4 | 详情→选集→播放 | 画面出现，进度条可拖 |
| 5 | 播放中返回直播 | 回到原频道，EPG 正常 |
| 6 | 关闭所有站点 | 坞消失、抽屉 tab 消失 |
| 7 | 断网搜索 | 提示超时，不崩、不卡 UI |
| 8 | 4 语言切换 | 无空白键 |
| 9 | 125% / 150% DPI | 卡片不裁切、详情窗完整 |
| 10 | 全屏模式 | 坞与详情不影响全屏浮层 |

## 5. 风险登记（实施期）

| 风险 | 触发点 | 处理 |
|---|---|---|
| 设置丢失 | 漏掉 `BuildSettings`/`ApplySettings` 任一处 | P0 专项验证 + 单测（`BuildSettings` 往返） |
| 布局抢空间 | 坞嵌入 `VideoArea` 继承鼠标处理器 | 用外层 `CenterColumn`，坞不在 `VideoArea` 内 |
| 播放状态污染 | 误用 `PlayChannel` 播点播 | 点播只走 `LoadFile` + `LocalFile` 事件；`CurrentChannel` 不动 |
| 站点接口差异 | 字段缺失/数字字符串/XML | 适配层容错 + 每站独立异常隔离 |
| 防盗链 403 | m3u8 校验 Referer/UA | 优先直连；失败提示「用播放器页打开」；必要时给 `MpvPlayer` 加 header 注入（单独小改，需你点头） |
| 版权/合规 | 用户添加站点 | 设置页 + 坞底双声明；不内置、不代理、不缓存媒体 |

## 6. 需要你确认的 6 个决策

1. **默认关闭**：`Vod.Enabled` 默认 `false`、坞默认收起——老用户零感知。（推荐）
2. **播放策略**：优先内置 mpv 直连 m3u8；只有站点不提供直链时用系统浏览器打开播放器页；**不做**网页反向解析/内置 WebView。（推荐）
3. **首版范围**：P0–P3 只做 JSON + XML；RSS 与抽屉备选放 P4。（推荐）如果要更快，也可以只做 JSON，XML/RSS 后置。
4. **站点存储**：跟 `user_settings.json` 一起存（导入/导出方便，量小）；不单独建站点文件。（推荐）
5. **详情窗 CTA**：首版只保留「播放」「在站点播放器打开」「刷新来源」，**收藏先不做**（现有收藏模型是电视频道，接点播要改模型）。（推荐）确认要的话放 P4。
6. **主源定义**：主源 = 搜索/播放优先级，不改变「同名条目仍列出来源」。是否还需要「只显示主源」开关默认开？（推荐默认关，用户自己开）

确认后我按 Phase 0 开工，每阶段结束给你：编译/测试结果 + 截图 + commit hash。
