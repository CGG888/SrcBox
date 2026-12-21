# 贡献指南 / Contributing to SrcBox

[简体中文](#简体中文) | [English](#english)

首先，感谢你愿意参与 SrcBox！无论是报告问题、改进文档、完善翻译，还是提交代码，都是对项目实实在在的帮助。

---

## 简体中文

### 参与前请先了解

- 参与本项目即表示你同意遵守[行为准则](./CODE_OF_CONDUCT.md)。
- 请先阅读 [README](./README.md)、[架构说明](./ARCHITECTURE.md) 和仓库中的开发约定（[AGENTS.md](./AGENTS.md)）。英文读者可阅读 [README_EN](./README_EN.md)。
- 本项目是播放器工具，不提供、不推荐任何频道源、M3U 播放列表、采集站或影视资源。请勿提交盗版内容、侵权链接、真实用户数据或来源不明的凭证。
- 安全问题请按照[安全政策](./SECURITY.md)私密报告，不要公开提交漏洞细节。

### 你可以如何贡献

- **报告 Bug**：提供可复现的信息，帮助定位问题。
- **提出改进建议**：说明使用场景、当前不便和期望行为。
- **改进文档与翻译**：修正错误、补充说明，同步各语言页面。
- **提交代码**：修复缺陷、补充测试或实现经过讨论的功能。

### 报告 Bug 与提出建议

1. 先在现有 [Issues](https://github.com/CGG888/SrcBox/issues) 中搜索，避免重复。请使用对应的 Issue 模板（如有）。
2. 尽量在最新正式版或 `main` 上复现，并说明实际使用的 SrcBox 版本或提交、Windows 版本、相关设置以及播放源类型（无需提供私有源地址）。
3. 描述**实际行为、期望行为**和最小复现步骤。涉及播放器时请注明格式、协议或功能场景；涉及界面时请附上截图或录屏。
4. 日志和截图请先脱敏，移除密码、访问令牌、Cookie、WebDAV 凭证、私有播放列表、真实频道地址及其他个人信息。
5. 提出功能建议时，请先说明要解决的问题，而不仅仅是实现方式。较大的功能或架构调整请先开 Issue 讨论范围和方案，避免投入大量工作后才发现与项目方向不符；是否采纳由维护者根据项目范围和维护成本判断。

### 开发环境

需要 Windows 10/11 x64、[.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。运行应用还需要准备好与项目兼容的 `libmpv-2.dll` 等依赖；获取方式、许可和放置位置见 [RELEASE.md](./RELEASE.md) 及 [第三方声明](./THIRD-PARTY-NOTICES.txt)。不要把本地二进制或构建输出提交到仓库。

```powershell
git clone https://github.com/CGG888/SrcBox.git
cd SrcBox
dotnet restore
dotnet build
dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
dotnet run
```

如需本地构建文档站点，需要 Node.js：

```powershell
npm install
npm run docs:build
```

文档构建过程中可能出现已有的 M3U 语法高亮降级提示；只要命令成功结束，并且没有新增错误或失效链接即可。预览文档可使用 `npm run docs:preview`。

### 分支与提交

- 外部贡献者请先 Fork 仓库，从最新的 `main` 创建功能分支，完成后向 `main` 提交 Pull Request。分支名建议使用 `fix/短描述`、`feat/短描述` 或 `docs/短描述`。
- 仓库维护者可以直接向 `main` 提交小而清晰的内部修改；不要在未经协调的情况下向 `main` 强制推送，也不要重写他人的提交历史。
- 提交信息使用英文，采用 Conventional Commit 风格：`<type>: <subject>`，正文按需使用英文条目说明原因和变更。

| Type | 说明 |
|------|------|
| `feat` | 新功能 |
| `fix` | Bug 修复 |
| `docs` | 文档更新 |
| `style` | 代码格式（不影响功能） |
| `refactor` | 重构（不改变预期行为） |
| `perf` | 性能优化 |
| `test` | 测试相关 |
| `chore` | 构建、工具或维护变更 |

示例：

```text
fix: keep the channel list visible after returning from browse mode

- Restore the previous panel state when browse mode exits
- Add regression coverage for the restore path
```

### 代码与文档约定

- **最小、聚焦的改动**：先阅读相关实现，沿用现有模式，不顺手格式化无关文件或做未讨论的大重构。
- **注释与命名**：代码注释使用英文；名称清晰，避免复制粘贴和无法解释的魔法数字。
- **WPF/MVVM 结构**：遵循 [ARCHITECTURE.md](./ARCHITECTURE.md) 的分层和现有模式。`MainWindow` 使用 `MainWindow.*.partial.cs` 分部类；播放器相关逻辑与 `MpvPlayer`、`MpvPlayerEngineAdapter` 协作，状态集中在 `MainShellViewModel`。
- **菜单、快捷键与设置**：新增菜单项应在 `Helpers/MenuBuilder.cs` 定义回调，并在 `MainWindowMenuManager.cs` 绑定；新增快捷键需同步 `MainWindowShortcutAction` 的枚举、解析与执行逻辑；涉及设置时同步默认值、序列化兼容和界面绑定。
- **缓存与播放语义**：遵循现有 M3U 缓存 TTL 与强制刷新约定，不要无意改变 `LoadChannels` 的缓存行为；mpv 属性通过现有封装设置，留意初始化阶段才生效的设置（如音量 gain/max）。
- **国际化**：所有用户可见文本不得硬编码。修改或新增界面文案时，请同步更新全部四个语言资源：`Resources/Strings.zh-CN.xaml`、`Resources/Strings.en-US.xaml`、`Resources/Strings.zh-TW.xaml`、`Resources/Strings.ru-RU.xaml`，并运行一致性测试。
- **兼容性与依赖**：尽量不引入新依赖；确需新增时请说明用途、许可证和维护情况，并评估对打包体积、安全及第三方声明的影响。修改配置格式、远程协议、录制格式或缓存结构时请考虑向后兼容。
- **文档**：面向用户的文档站点位于 `docs/`，包含简体中文、English、繁體中文和 Русский 四个语言目录。功能、界面或截图发生变化时，请更新对应语言的文档与截图；不熟悉其他语言时可以先更新中文和英文，并在 PR 中说明需要协助翻译的范围。
- **截图与示例**：仅使用你有权展示的画面和数据，移除个人隐私、真实源地址和凭证。不要提交 `bin/`、`obj/`、`Output/`、文档构建产物、本地数据库、日志或私密配置。

### 测试与验证

提交前至少运行：

```powershell
dotnet build
dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
```

- 修复缺陷时尽量在 `Tests/` 中添加或更新回归测试；新增逻辑请在 PR 中说明覆盖了哪些场景和边界。
- 直播、解码、硬件加速、多屏、录制、WebDAV、Web Remote、语音等依赖真实环境的功能，单元测试无法完全覆盖。请在适用的 Windows 环境手动验证，并记录操作步骤、预期结果、实际结果和必要的脱敏日志。
- 提交前检查 `git diff` 与 `git status`，确认没有调试代码、敏感信息、无关改动或生成文件。
- 文档改动请运行 `npm run docs:build`，并在本地预览中检查关键页面；界面改动建议附上最新截图或录屏。

### Pull Request

- 一个 PR 尽量只解决一个问题，保持范围清晰；改动较大时可以拆分为可独立审查的提交或 PR。
- 如果 `main` 已有新提交，请先同步并解决冲突，再确认构建和测试通过。
- 在 PR 中说明背景、实现方式、对用户的影响、兼容性或已知限制。涉及界面变化时请提供截图。
- 维护者会进行审查并可能要求修改。提交 PR 不代表一定会被合并；外部贡献者不具有仓库审批权限，正式发布和代码签名由维护者按照[代码签名政策](./CODE_SIGNING_POLICY.md)处理。
- 除非维护者要求，请不要在功能 PR 中自行修改发布版本号、打标签、创建 Release 或上传第三方构建产物。

建议的 PR 描述格式：

```markdown
## 描述
简要说明本次变更和要解决的问题。

## 变更内容
- 列出主要改动

## 测试情况
- [x] 已运行 dotnet build
- [x] 已运行 dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
- [x] 已手动验证（请注明系统、版本、步骤与结果）
```

### 许可与责任

除非另有明确说明，你提交的贡献将按项目的 [MIT License](./LICENSE.txt) 授权并纳入项目。请只提交你原创或有权按兼容许可提交的内容，并保留第三方版权和许可声明。提交即表示你确认自己有权作出该授权，且贡献不包含盗版资源、他人隐私、泄露的密钥或未经授权的第三方代码。

再次感谢你的参与！认真、具体、友善的贡献会让 SrcBox 对所有用户都更好。

---

## English

### Before you start

- By participating, you agree to follow the [Code of Conduct](./CODE_OF_CONDUCT.md).
- Read the [English README](./README_EN.md), the [architecture overview](./ARCHITECTURE.md), and the repository's development conventions ([AGENTS.md](./AGENTS.md)).
- SrcBox is a player tool. It does not provide or recommend channel sources, M3U playlists, collection sites or video resources. Do not submit pirated material, infringing links, real user data or credentials of unknown origin.
- Report security vulnerabilities privately as described in the [Security Policy](./SECURITY.md), never with public exploit details.

### Ways to contribute

- **Report bugs** with enough detail to reproduce the problem.
- **Suggest improvements** by describing the use case, current pain point and expected behavior.
- **Improve documentation and translations**, keeping localized pages in sync where practical.
- **Send code** for fixes, tests or features discussed with maintainers.

### Reporting bugs and proposing ideas

1. Search existing [Issues](https://github.com/CGG888/SrcBox/issues) first and use the relevant issue template if one is available.
2. Reproduce on the latest stable release or `main` where possible. Include the SrcBox version or commit, Windows version, relevant settings and the kind of source you use, without sharing private source addresses.
3. Describe the **actual behavior**, **expected behavior** and minimal reproduction steps. For playback issues, mention the format, protocol or feature involved. Include screenshots or recordings for UI issues.
4. Redact logs and screenshots first: remove passwords, access tokens, cookies, WebDAV credentials, private playlists, real channel addresses and personal information.
5. For feature requests, start with the problem you want to solve, not only the proposed implementation. Discuss larger features or architectural changes in an issue before investing substantial work, since scope and maintenance cost affect whether a change fits the project.

### Development setup

You need Windows 10/11 x64 and the [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Running the app also requires a compatible `libmpv-2.dll` and related dependencies. See [RELEASE.md](./RELEASE.md) and [third-party notices](./THIRD-PARTY-NOTICES.txt) for requirements, licensing and placement. Do not commit local binaries or build output.

```powershell
git clone https://github.com/CGG888/SrcBox.git
cd SrcBox
dotnet restore
dotnet build
dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
dotnet run
```

Building the documentation locally additionally requires Node.js:

```powershell
npm install
npm run docs:build
```

The VitePress build may print existing M3U grammar-fallback notices. A successful exit without new errors or broken links is acceptable. Use `npm run docs:preview` to preview locally.

### Branches and commits

- External contributors should fork the repository, create a topic branch from the latest `main` and open a pull request against `main`. Suggested branch names are `fix/short-description`, `feat/short-description` and `docs/short-description`.
- Maintainers may commit small, focused internal changes directly to `main`. Do not force-push `main` or rewrite other people's history without coordination.
- Write commit messages in English using `<type>: <subject>`, with an optional English body explaining the reason and details.

| Type | Purpose |
|------|---------|
| `feat` | New feature |
| `fix` | Bug fix |
| `docs` | Documentation update |
| `style` | Formatting only, no functional change |
| `refactor` | Refactoring without changing expected behavior |
| `perf` | Performance improvement |
| `test` | Test-related change |
| `chore` | Build, tooling or maintenance change |

Example:

```text
fix: keep the channel list visible after returning from browse mode

- Restore the previous panel state when browse mode exits
- Add regression coverage for the restore path
```

### Code and documentation conventions

- **Keep changes small and focused.** Read the relevant implementation first, follow existing patterns, and avoid unrelated formatting or unrequested large refactors.
- **Comments and names.** Write code comments in English. Use clear names and avoid unexplained magic numbers or copy-paste logic.
- **WPF/MVVM structure.** Follow the layers and patterns in [ARCHITECTURE.md](./ARCHITECTURE.md). `MainWindow` logic is split across `MainWindow.*.partial.cs` files; playback cooperates with `MpvPlayer` and `MpvPlayerEngineAdapter`, and shared state lives in `MainShellViewModel`.
- **Menus, shortcuts and settings.** Define menu callbacks in `Helpers/MenuBuilder.cs` and bind them in `MainWindowMenuManager.cs`. New shortcuts require matching updates to `MainWindowShortcutAction`, action resolution and execution. Settings changes should keep defaults, serialization compatibility and UI bindings in sync.
- **Cache and playback semantics.** Respect the existing M3U cache TTL and forced-refresh conventions; do not unintentionally change `LoadChannels` cache behavior. Set mpv properties through the existing wrappers and note settings that only take effect during initialization, such as volume gain/max.
- **Internationalization.** Do not hardcode user-visible text. When changing UI strings, update all four language resources: `Resources/Strings.zh-CN.xaml`, `Resources/Strings.en-US.xaml`, `Resources/Strings.zh-TW.xaml` and `Resources/Strings.ru-RU.xaml`, then run the consistency tests.
- **Compatibility and dependencies.** Avoid new dependencies where practical. If one is needed, explain its purpose, license and maintenance status and consider packaging size, security and third-party notices. Preserve backward compatibility where possible for settings, remote APIs, recording formats and cache layouts.
- **Documentation.** The documentation site under `docs/` has Simplified Chinese, English, Traditional Chinese and Russian sections. Update relevant localized pages and screenshots when features or UI change. If you cannot update every language, update Chinese and English and note in the PR what still needs translation.
- **Screenshots and examples.** Use only material and data you may show, and redact private information, real source addresses and credentials. Do not commit `bin/`, `obj/`, `Output/`, generated docs, local databases, logs or private settings.

### Testing and verification

Run at least:

```powershell
dotnet build
dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
```

- Add or update regression tests under `Tests/` when fixing a bug. Describe the covered scenarios and edge cases in the PR.
- Live playback, decoding, hardware acceleration, multi-screen mode, recording, WebDAV, Web Remote and voice features depend on a real environment and cannot be fully covered by unit tests. Verify the relevant flow manually on Windows and record the steps, expected and actual results, and redacted logs where useful.
- Review `git diff` and `git status` before submitting. Remove debug code, secrets, unrelated edits and generated files.
- For documentation changes, run `npm run docs:build` and check the affected pages in the local preview. Include updated screenshots or a recording when changing the UI.

### Pull requests

- Keep each PR focused on one problem, and split large work into reviewable commits or pull requests where appropriate.
- If `main` has moved, update your branch, resolve conflicts and re-run build and tests.
- Explain the background, implementation, user impact, compatibility considerations and known limitations. Include before/after screenshots for UI changes.
- Maintainers review pull requests and may request changes. Opening a PR does not guarantee it will be merged. External contributors do not have approval rights; releases and official code signing are handled by maintainers under the [Code signing policy](./CODE_SIGNING_POLICY.md).
- Do not change release versions, create tags or releases, or upload third-party build artifacts in a feature PR unless a maintainer asks you to.

Suggested PR format:

```markdown
## Description
Briefly describe the change and the problem it solves.

## Changes
- List the main changes

## Testing
- [x] Ran dotnet build
- [x] Ran dotnet test .\Tests\LibmpvIptvClient.Tests.csproj
- [x] Verified manually (include OS, version, steps and results)
```

### Licensing and responsibility

Unless explicitly stated otherwise, your contributions are licensed under the project's [MIT License](./LICENSE.txt) and incorporated into the project. Submit only material you wrote or are entitled to contribute under a compatible license, and preserve third-party copyright and license notices. By submitting, you confirm that you have the right to make that contribution and that it contains no pirated material, other people's private data, leaked keys or unauthorized third-party code.

Thank you for contributing! Clear, specific and kind contributions make SrcBox better for everyone.
