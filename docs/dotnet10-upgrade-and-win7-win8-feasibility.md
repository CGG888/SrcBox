# SrcBox .NET 8 → .NET 10 升级可行性 & Windows 7/8 支持评估报告

> 评估日期：2026-12-14
> 评估对象：SrcBox v1.1.23（`net8.0-windows`，WPF + WinForms，libmpv 播放内核）
> 实测环境：Windows 10 Enterprise LTSC 1809（build 17763）x64；SDK 10.0.405；代码分支 `net10-eval`（基于 `eba834f` 检出）
> 结论一句话：**升级 .NET 10 可行（已实测通过）；但 Win7 / Win8.x 不可行，且这与是否升级无关——当前 .NET 8 版本本来就不支持 Win7/8.x。**

---

## 0. 结论速览

| 评估项 | 结论 | 说明 |
|---|---|---|
| 升级 .NET 10（net10.0-windows） | ✅ **可行** | 编译 0 错误；655 个单测 654 通过/1 跳过（与 net8 基线完全一致）；自包含发布 + 启动冒烟通过 |
| 支持 Windows 7 / 8 / 8.1 | ❌ **不可行** | .NET 10 与 libmpv 双重硬门槛；`.NET 8` 同样不支持 |
| 建议升级时机 | **立即** | .NET 8 已于 2026-11-10 停止支持（EOL），不再有安全补丁；.NET 10 为 LTS，支持至 2028-11-14 |
| 预计工作量 | 1~3 人日 | 需改 5 类工程文件 + 若干过时 API；代码改动小 |

---

## 1. 现状与背景

### 1.1 当前技术栈

- 目标框架：`net8.0-windows`（`LibmpvIptvClient.csproj:4`），`UseWPF` + `UseWindowsForms`，可空引用开启。
- 关键依赖（`LibmpvIptvClient.csproj:26-38`）：

| 包 | 版本 | 备注 |
|---|---|---|
| ModernWpfUI | 0.9.6 | UI 主题库，更新趋缓 |
| SixLabors.ImageSharp | 2.1.9 | 纯托管图像编解码（WebP 等），**2.1.9 有已知漏洞告警** |
| Microsoft.Xaml.Behaviors.Wpf | 1.1.122 | |
| ManySpeech.AliParaformerAsr | 1.1.9 | 离线语音识别（ONNX） |
| Downloader | 4.1.1 / Fleck 1.2.0 / QRCoder 1.8.0 | |
| System.Text.Encoding.CodePages | 8.0.0 | |

- 播放内核：`libmpv-2.dll`（v0.41.0-744-g304426c39），随程序分发（约 114.8 MB），仓库不跟踪该文件。
- 发布链：`dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=false` → `bin\Release\net8.0-windows\win-x64\publish` → Inno Setup（`setup.iss`）打安装包；CI 见 `.github/workflows/release.yml`。
- 现有系统要求：README 标注 Windows 10/11 x64 + .NET 8.0 SDK。

### 1.2 一个关键前提：当前版本已经不可能运行在 Win7/8.x 上

- `.NET 8` 官方支持矩阵的最低版本是 **Windows 10 1607**（Windows 7 SP1 / 8.1 在 .NET 6 之后被移除）。
- `libmpv-2.dll`（0.41 构建）导入表里存在**静态导入**的 `SetThreadDescription`（KERNEL32，Windows 10 1607+），以及 `WaitOnAddress`、`PathCchCanonicalizeEx`、`RoGetActivationFactory`、`GetDpiForMonitor` 等 Win8/8.1+ API；mpv 官方 README 明确写明 **“Windows 10 1607 or later”**。
- 也就是说：**无论是否升级 .NET 10，Win7/8.x 都已不是可支持目标**；升级不会缩小现有兼容范围，反而把"实际能跑的系统"与"官方支持的系统"对齐。

---

## 2. 实测验证结果（.NET 10）

### 2.1 编译

- 改动：仅把主项目与测试项目 TFM 改为 `net10.0-windows`（暂用独立 worktree 评估，未动主分支）。
- 首次编译：**11 个 CS0104**（`ContextMenu`/`MenuItem` 同时存在于 `System.Windows.Controls` 与 `System.Windows.Forms`，.NET 10 WPF 参考程序集暴露类型后产生歧义，编译错误而非警告）。
- 修复：在 6 个文件中加 using 别名：

| 文件 | 新增别名 |
|---|---|
| `Helpers/MenuBuilder.cs` | `using MenuItem = System.Windows.Controls.MenuItem;` |
| `Architecture/Presentation/View/MainWindowMenuManager.cs` | `using ContextMenu = System.Windows.Controls.ContextMenu;` `using MenuItem = System.Windows.Controls.MenuItem;` |
| `Architecture/Presentation/View/MainWindowRecordingManager.cs` | `using ContextMenu = ...; using MenuItem = ...;` |
| `Architecture/Presentation/Mvvm/MainWindow/MainWindowChannelContextMenuManager.cs` | 同上 |
| `Architecture/Presentation/Mvvm/MainWindow/MainWindowTopOverlayMenuViewModel.cs` | 同上 |
| `Controls/Components/OverlayControls.xaml.cs` | 同上 |

- 修复后：**0 错误**（约 7~10 秒增量构建）。
- 剩余警告均为既有问题（net8 下同样存在），与 .NET 10 升级无必然关联：
  - `SYSLIB0057` ×4：`Services/WebRemote/WebRemoteCertificateService.cs:435/453/491/580`（`X509Certificate2` 构造函数/`Import` 在 .NET 9+ 标记过时，建议改 `X509CertificateLoader`）；
  - `WFO0003`：`app.manifest` 中的高 DPI 声明建议改由 `ApplicationHighDpiMode` 配置（仅警告）；
  - `CS0108`：`Architecture/Presentation/Mvvm/Vod/VodDockViewModel.cs:964`（`VodHistoryItem.Title` 隐藏基类成员）；
  - 大量 `CS8602/CS8604/CS8625/CS4014`（可空/未 await）——net8 既有。

### 2.2 单元测试

- 结果（LF 换行检出、非沙箱路径下运行）：**通过 654 / 跳过 1 / 失败 0，合计 655**，与 `net8` 基线逐项一致（相同用例数）。
- 过程中排除了两个**与 .NET 10 无关**的环境因素，避免误判：

| 现象 | 根因 | 结论 |
|---|---|---|
| `testhost` 启动即崩：`Win32Exception(5) 拒绝访问`（`Process.EnableRaisingEvents` → `OpenProcess`） | 本机沙箱对特定路径下的进程令牌限制导致无法打开父进程句柄；把同一份产物复制到 `%TEMP%` 或常规路径即恢复正常。与 .NET/Test SDK 版本无关（Test SDK 17.8 与 18.13 均复现） | 环境限制，非升级风险 |
| `BuildRootCaProfile_InstallsTheRootAsAnAppleRootPayload` 失败 | worktree 检出时文件为 CRLF，而断言字符串用 `\n`、生成用的 verbatim 字符串继承了源文件换行（CRLF） | 换行符不匹配；把相关文件转 LF 后 654/654 通过。仓库无 `.gitattributes`，建议补 `* text=auto eol=lf` 或修测试使其与换行无关 |

### 2.3 发布与体积

| 项目 | net8（基线） | net10 | 变化 |
|---|---|---|---|
| 自包含产物（win-x64，含 libmpv） | 614 文件 / 295.8 MB | 628 文件 / 307.5 MB | **+14 文件 / +11.7 MB（约 +3.9%）** |

- net10 新增组件主要为 WPF 10 拆分/新增程序集：`PresentationFramework.Fluent.dll`、`System.Private.Windows.Core.dll`、`System.Private.Windows.GdiPlus.dll`、`System.Windows.Primitives.dll`、`System.Formats.Nrbf.dll`、`System.IO.Pipelines.dll`、`System.Linq.AsyncEnumerable.dll`、`System.Net.ServerSentEvents.dll`、`clrgcexp.dll`（GC 配置）、`ModernWpf` 的 Fluent 资源等；net8 独有的 `mscordaccore_amd64_..._8.0.*.dll` 消失。
- 体积增长可控（≈4%），主要来自框架自身；SingleFile/ReadyToRun 关闭时与 net8 发布策略一致。

### 2.4 启动冒烟

- 在 win-x64 自包含产物目录放入 `libmpv-2.dll` 后直接启动 `SrcBox.exe`：进程 15 秒内保持存活，主窗口标题为“源匣 (SrcBox)”，未崩溃。
- 说明 .NET 10 + 现有 WPF/WinForms/libmpv 组合在运行时可用（该机同时也是 .NET 10 官方支持矩阵内的 Windows 10 1809 LTSC）。

---

## 3. Windows 7 / 8.x 支持评估

### 3.1 .NET 10 官方 OS 支持矩阵（2026-12 现行）

| 系统 | .NET 10 支持情况 |
|---|---|
| Windows 11 26H1 / 25H2 / 24H2 / 23H2 | ✅（仅 Enterprise / Education 等受支持 SKU） |
| Windows 10 22H2 / 21H2 | ✅ 仅 LTSC / Enterprise（消费者版已不在官方矩阵） |
| Windows 10 1809 / 1607 | ✅ 仅 LTSC / Enterprise（本机 1809 LTSC 实测通过） |
| Windows Server 2025 / 23H2 / 2022 / 2019 / 2016 / 2012 R2 / 2012 | ✅ |
| **Windows 8.1** | ❌ 不支持（最后支持版本为 .NET 6） |
| **Windows 7 SP1（含 ESU）** | ❌ 不支持（最后支持版本为 .NET 6，2024-11-12 已 EOL） |

### 3.2 双重硬门槛

即便忽略 .NET 运行时，`libmpv-2.dll` 也加载不了：

| 依赖 | 最低 Windows | 失败表现 |
|---|---|---|
| `SetThreadDescription`（静态导入 KERNEL32） | Win10 1607 | `DllNotFound/EntryPointNotFound`，启动即崩 |
| `WaitOnAddress`、`PathCchCanonicalizeEx`、`RoGetActivationFactory`、`GetSystemTimePreciseAsFileTime` | Win8 | 同上 |
| `GetDpiForMonitor` | Win8.1 | 同上 |

> mpv 项目自 0.33 起停止支持 Win7；0.41 的官方要求是 Windows 10 1607+。

### 3.3 如果业务上必须支持 Win7 / 8.x（成本评估）

| 方案 | 代价 | 结论 |
|---|---|---|
| A. 回退到 .NET 6 + 旧版 mpv（0.32/0.33 之前兼容 Win7 的构建） | .NET 6 已于 2024-11-12 EOL，无安全补丁；旧 mpv 无维护；需回退大量 .NET 6 之后 API 与现代 WPF 行为 | ❌ 不推荐 |
| B. 改用 .NET Framework 4.8.1（原生支持 Win7 SP1）+ 自研/替换播放后端 | 需重写大量 async/新 API 代码；必须换掉 libmpv（或找 Win7 兼容构建）；工量以人月计 | ❌ 不推荐 |
| C. 维持 Win10+ 目标（现状 + 升级 .NET 10） | 零额外成本，且 Win7/8.x 本身已无安全更新 | ✅ **推荐** |

---

## 4. 升级风险与注意事项

1. **过时 API（中风险，建议顺手修）**
   - `SYSLIB0057`：`WebRemoteCertificateService.cs:435/453/491/580` → 改用 `X509CertificateLoader.LoadCertificate` / `LoadPkcs12`。.NET 10 仍可运行，但属"未来将被移除"路径。
2. **CS0104 类型歧义（必须修）**：已用 using 别名处理 6 处文件；这是 .NET 10 编译错误的唯一来源。
3. **测试 SDK**：`Microsoft.NET.Test.Sdk` 17.8 在 net10 + 本机环境下配合 MSTest 3.1.1 可编译；评估中已升到 18.13.0。建议升级时同步更新到最新 18.x，并验证 `coverlet.collector 6.0.0` 的覆盖率收集（本机受沙箱限制未最终验证）。
4. **既有依赖健康度（与 TFM 无关，但建议一并处理）**
   - SixLabors.ImageSharp 2.1.9：`NU1902/NU1903` 已知漏洞告警（含内存安全类），建议升级到 3.x（注意 API/命名空间不兼容）。
   - ModernWpfUI 0.9.6：可编译可运行，但社区活跃度低；.NET 10 自带 WPF Fluent 主题（`ThemeMode`），可评估逐步替换。
5. **WPF/WinForms 行为变化**：`WFO0003`（manifest 高 DPI 声明）仅警告；`app.manifest` 的 manifest 声明在 net10 依然有效，但建议迁移到 `ApplicationHighDpiMode` 以避免未来移除。
6. **需要人工回归的点**：多显示器 DPI 切换、Fluent/ModernWpf 主题视觉、Web 远程（HTTPS/PWA/推送）、预约录制、时移回看、单文件/安装包升级路径、代码签名与自动更新。

---

## 5. 升级实施清单（按顺序）

| # | 文件/环节 | 改动 | 验证 |
|---|---|---|---|
| 1 | `LibmpvIptvClient.csproj:4` | `net8.0-windows` → `net10.0-windows` | `dotnet build` 0 错误 |
| 2 | 上述 6 个 UI/Menu 文件 | 加 `ContextMenu`/`MenuItem` using 别名 | 编译通过 |
| 3 | `Tests/LibmpvIptvClient.Tests.csproj` | TFM → `net10.0-windows`；Test SDK → 18.x | `dotnet test` 654/1/0 |
| 4 | `Services/WebRemote/WebRemoteCertificateService.cs` | 4 处 `X509Certificate2` → `X509CertificateLoader` | 编译无 SYSLIB0057 |
| 5 | `setup.iss:78-79` | 路径 `net8.0-windows` → `net10.0-windows` | 安装包构建成功 |
| 6 | `build_release.bat:8-24` | 同上路径 | 脚本发布成功 |
| 7 | `.github/workflows/release.yml:115` | `dotnet-version: 8.0.x` → `10.0.x` | CI 发布成功 |
| 8 | `README.md`、`RELEASE.md:14/30`、`docs/*/guide/development.md:25` | 版本/路径文档更新（4 语言） | 文档一致 |
| 9 | 建议新增 `.gitattributes` | `* text=auto eol=lf`（修 CRLF 断言坑） | 测试与换行无关 |
| 10 | 人工回归 | 见 4.6 | 全功能清单 |

> 注：升级不改变 `libmpv-2.dll` 依赖，也不需要改播放器代码。

---

## 6. 最终建议

1. **升级到 .NET 10（net10.0-windows，LTS 至 2028-11-14）**：本机已完整走通编译 → 单测 → 自包含发布 → 启动冒烟，改动面小、风险低。
2. **放弃 Win7/8.x 支持**：这是 .NET 6 时代之后既成事实（libmpv 与 .NET 8 都不支持），不是 .NET 10 带来的回归；继续兼容的维护成本远高于收益。
3. 升级时顺带清理：`SYSLIB0057`、ImageSharp 漏洞、`.gitattributes`、Test SDK/Coverlet 版本，并在 CI 上跑一次真实 Windows Server 2022 矩阵验证。
4. 与用户沟通时可直接引用：**“.NET 10 官方最低 Windows 10 1607（LTSC/Enterprise），libmpv 同样要求 Win10 1607+；Win7/8.1 最后可用的 .NET 是 6，已 EOL。”**

---

## 附录 A：关键实测命令

```powershell
# 安装 .NET 10 SDK（用户目录，避免影响系统）
dotnet-install.ps1 -Channel 10.0 -InstallDir "$env:TEMP\dotnet10"

# 编译
& "$env:TEMP\dotnet10\dotnet.exe" build .\LibmpvIptvClient.csproj -c Release --nologo

# 单测（注意：本机需在非受限路径运行，见 2.2）
& "$env:TEMP\dotnet10\dotnet.exe" test .\Tests\LibmpvIptvClient.Tests.csproj -c Release --nologo

# 自包含发布
& "$env:TEMP\dotnet10\dotnet.exe" publish .\LibmpvIptvClient.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=false -p:PublishReadyToRun=false -o out
```

## 附录 B：实测输出摘要

- 编译：`0 个错误`（警告仅为既有 nullable/过时 API/manifest DPI）。
- 测试：`已通过! - 失败: 0，通过: 654，已跳过: 1，总计: 655`（net10 与 net8 基线一致）。
- 发布：net8 614 文件/295.8 MB；net10 628 文件/307.5 MB（+3.9%）。
- 冒烟：`SrcBox.exe` 启动 15 秒存活，窗口标题“源匣 (SrcBox)”。
- OS 支持证据：本机 Windows 10 1809 LTSC（build 17763）在 .NET 10 官方矩阵内并通过全部实测。
