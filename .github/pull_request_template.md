## 变更说明

<!-- 说明背景、要解决的问题、实现方式和对用户的影响；一个 PR 尽量只聚焦一个问题。 -->

- 背景/问题：
- 实现方式：
- 用户影响：

## 关联议题

<!-- 使用 Fixes #123、Closes #123 或 Refs #123；没有关联议题时请说明原因。 -->

Fixes #

## 变更内容

<!-- 列出主要改动，按模块说明更便于审查。 -->

-

## 影响与兼容性

<!-- 按实际情况勾选并补充说明；不适用可注明。 -->

- [ ] 界面或交互变化（附改动前后截图或录屏）
- [ ] 新增或修改设置项（默认值、序列化兼容与界面绑定已同步）
- [ ] 菜单或快捷键变更（MenuBuilder、MainWindowMenuManager 与 ShortcutAction 已同步）
- [ ] 用户可见文案变更（`Resources/Strings.zh-CN.xaml`、`Strings.en-US.xaml`、`Strings.zh-TW.xaml`、`Strings.ru-RU.xaml` 已同步）
- [ ] M3U 缓存语义、录制格式、远程协议或数据结构变化（已说明兼容性或迁移方式）
- [ ] 新增或调整依赖（已说明用途、许可证及对第三方声明和打包体积的影响）
- [ ] 文档站点与截图已更新（中文 / English / 繁體中文 / Русский，或注明待翻译范围）

## 测试情况

- [ ] 已运行 `dotnet build`
- [ ] 已运行 `dotnet test .\Tests\LibmpvIptvClient.Tests.csproj`
- [ ] 已在 `Tests/` 添加或更新回归测试（说明覆盖的场景与边界；不适用请注明）
- [ ] 已手动验证真实环境流程（注明 Windows 版本、SrcBox 版本、步骤、预期与实际结果）
- [ ] 文档改动已运行 `npm run docs:build` 并本地预览关键页面（如适用）

<!-- 补充测试结果、脱敏日志或截图；请勿包含令牌、密码、Cookie、WebDAV 凭证、私有播放列表或真实频道地址。 -->

## 合并前检查清单

- [ ] 已阅读 [CONTRIBUTING.md](https://github.com/CGG888/SrcBox/blob/main/CONTRIBUTING.md)、[ARCHITECTURE.md](https://github.com/CGG888/SrcBox/blob/main/ARCHITECTURE.md) 与 [AGENTS.md](https://github.com/CGG888/SrcBox/blob/main/AGENTS.md)，改动保持最小且聚焦
- [ ] 已同步最新 `main` 并解决冲突
- [ ] 代码注释与提交信息使用英文，提交符合 `<type>: <subject>` 约定
- [ ] 未包含调试代码、本地日志、`bin/`、`obj/`、`Output/`、本地数据库、私密配置或真实源地址
- [ ] 未包含盗版资源、侵权链接、他人隐私或来源不明的凭证；贡献按 MIT 许可授权
- [ ] 未自行修改版本号、打标签、创建 Release 或上传构建产物（维护者要求除外）
- [ ] 如为较大功能或架构调整，已事先通过 Issue 讨论方案
- [ ] 已检查 `git diff` 与 `git status`，无无关改动或生成文件
