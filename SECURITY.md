# 安全政策 / Security Policy

[简体中文](#简体中文) | [English](#english)

---

## 简体中文

### 报告安全漏洞

我们感谢并欢迎以负责任的方式报告 SrcBox 的安全问题。**请不要通过公开 Issue、Pull Request、 Discussions（如可用）、评论或社交媒体披露漏洞细节、利用代码、真实凭证或用户数据。**

首选渠道是 GitHub 的私密漏洞报告：

1. 打开仓库的 [Security 页面](https://github.com/CGG888/SrcBox/security)。
2. 如果显示 **Report a vulnerability**，请通过该表单私密提交报告。
3. 如果该入口不可用，请不要公开发布细节；请通过 GitHub 联系维护者 [@CGG888](https://github.com/CGG888)，仅说明你需要报告安全问题并请求建立私密沟通渠道。若只能先创建公开 Issue，请不要包含漏洞位置、利用方式或任何敏感信息。

请只向项目维护者提交属于本政策范围内的报告，不要借此测试或访问他人的账号、设备、网络或数据。

### 一份好的报告应包含

- **受影响组件**：例如播放器核心、M3U/EPG/点播解析、Web Remote、录制或 WebDAV、更新器、文档站点或 CI。
- **版本与环境**：SrcBox 版本或完整提交哈希、Windows 版本、安装包或源码构建方式，以及相关的非敏感配置。
- **影响**：漏洞允许攻击者做什么，需要哪些前提条件，影响是限于本机、同一局域网还是远程。
- **复现步骤**：尽可能使用你自己的测试数据给出最小、稳定的复现步骤。
- **脱敏证据**：必要的日志、截图或概念验证。请移除访问令牌、密码、Cookie、WebDAV 凭证、私有播放列表、真实频道地址、个人信息和任何不属于你的数据。
- **可选信息**：你建议的修复方向，以及是否计划公开披露、希望如何署名。

请不要附带真实用户数据、可大规模滥用的工具或与复现无关的敏感文件。维护者可能会请求补充信息或提供更安全的材料传递方式。

### 我们如何处理

- 项目由维护者以开源方式运营，我们会尽力及时确认、评估和修复报告，但不承诺固定的响应时间、修复期限或奖励。
- 维护者会先确认报告是否属于本项目范围，并可能与上游项目或 GitHub 协调处理。
- 在修复和发布准备就绪前，请不要公开漏洞细节或利用代码。我们会与你协商披露时间，并在合适时通过 GitHub Security Advisory、发布说明或致谢致谢报告者（署名需经你同意）；如你希望匿名，我们也会尊重。
- 如果我们认为报告不属于本项目范围，会尽可能说明原因并建议联系相关上游或服务提供方。
- 请仅通过私密渠道提交报告，以便我们在没有额外干扰的情况下完成评估和修复。

### 支持的版本

安全修复面向最新的受支持稳定版本，并会纳入 `main` 分支的后续版本。目前受支持的是最新的 v1.1.x 稳定补丁版本；项目不承诺为旧版本单独提供安全更新。

请先在最新版本或 `main` 上确认问题是否仍然存在。如果问题只存在于旧版本，请升级后重试，并在报告中注明测试过的版本。获取官方版本时，请优先使用本仓库的 GitHub Releases，并核实签名和来源。

### 在范围内

以下是我们在本项目代码和官方发布流程中关注的安全问题示例，不是穷尽列表：

- 在 SrcBox 中通过恶意或不可信的播放列表、EPG、媒体元数据、HTTP 响应、字幕、图片、更新数据等触发的任意代码执行、命令注入、路径遍历、任意文件读取/写入或越界访问。
- Web Remote 的认证或授权绕过、未经授权控制播放器、跨站脚本（XSS）、跨站请求伪造（CSRF）、DNS 重绑定、证书或私钥泄露、访问令牌/明文密码泄露，以及日志脱敏不完整。
- 本地接口、远程控制、截图、录制、WebDAV、语音、更新或诊断功能中的权限绕过、凭证泄露、敏感信息外泄或不安全的数据传输。
- 官方构建、发布或更新流程中的供应链问题，例如来源校验或签名验证绕过、工作流权限滥用、构建产物被篡改或发布凭证泄露。
- 官方文档站点源码中的脚本注入或敏感信息泄露。
- 用户配置或隐私数据的非预期外传，例如将凭证、配置、历史或日志发送到未由用户配置的服务。

第三方库中的问题如果只有在 SrcBox 的使用方式或集成代码下才可利用，也欢迎报告并说明具体利用路径。

### 不在范围内

- libmpv、mpv、FFmpeg、.NET、Windows、浏览器、路由器、IPTV 网关或其他第三方组件的纯上游漏洞。请先向对应上游报告；如果 SrcBox 的集成扩大了影响，也欢迎告知我们。
- 由用户自行配置和操作的 IPTV、M3U/EPG、AppleCMS 点播接口、豆瓣、WebDAV、代理、网关或其他第三方服务自身的问题。本项目不控制这些服务，也不对其内容或安全性作保证。
- 仅影响已停止支持的旧版本、已修复且可升级解决的问题，或者没有实际安全影响的纯理论报告。
- 缺少不影响安全性的加固头、最佳实践建议、依赖版本的常规升级提醒（除非已证明在本项目中有可利用影响）。
- 垃圾邮件、社会工程、钓鱼、对第三方或公共网络发起压力测试/拒绝服务、物理接触攻击，以及需要攻击者已经拥有设备管理员权限、能修改程序文件或已完全控制本机的前提。
- 违反法律法规、第三方服务条款或本政策边界的测试。

### 善意研究与测试边界

我们欢迎在合法、善意的前提下开展安全研究，但本政策**不是**对任何第三方系统、账号、网络或数据的测试授权。请遵守以下边界：

- 只测试你拥有或明确获授权管理的 SrcBox 实例、测试数据和测试环境。
- 不得访问、修改、删除或公开他人的数据，不得在他人设备上持久化，不得扩大访问范围，不得横向移动或利用发现的漏洞牟利。
- 不得进行拒绝服务、自动化大规模探测、垃圾信息、社会工程、钓鱼或干扰公共网络和第三方服务的测试。
- 如果测试可能影响真实用户、第三方服务或数据安全，请先停止，并通过私密渠道与维护者沟通。
- 给项目合理的时间评估和修复问题，在协调的披露时间之前不要公开漏洞细节。

如果测试导致数据泄露、系统异常或其他风险，请立即停止并私密通知维护者。

### 给用户的安全建议

- 只从官方 GitHub Releases 下载并安装 SrcBox；不要使用来源不明、被重新打包或要求关闭安全软件的版本。
- 如果启用 Web Remote，请阅读[安全设置](https://srcbox.top/guide/web-remote#安全设置)。仅在可信的局域网使用，启用访问密码并优先使用 HTTPS，不要把端口直接暴露到公网。
- 不要在公开 Issue、日志或截图中粘贴密码、访问令牌、Cookie、WebDAV 凭证、私有播放列表、真实频道地址或个人信息。分享日志前请先脱敏。
- 保持系统和相关组件更新，并只使用你有权访问的合法内容源。

---

## English

### Reporting a vulnerability

We welcome responsible reports of security issues in SrcBox. **Do not disclose vulnerability details, exploit code, real credentials or user data through public issues, pull requests, discussions (if enabled), comments or social media.**

The preferred channel is GitHub private vulnerability reporting:

1. Open the repository's [Security page](https://github.com/CGG888/SrcBox/security).
2. If **Report a vulnerability** is available, submit your report privately through that form.
3. If that option is unavailable, do not publish details publicly. Contact the maintainer [@CGG888](https://github.com/CGG888) on GitHub, state only that you need to report a security issue and ask for a private channel. If you can only open a public issue first, do not include the vulnerability location, exploitation method or any sensitive information.

Please send only reports within this policy's scope to the project maintainers, and do not use the report to test or access another person's accounts, devices, networks or data.

### What to include

- **Affected component**: for example the player core, M3U/EPG/VOD parsing, Web Remote, recording or WebDAV, updater, documentation site or CI.
- **Version and environment**: the SrcBox version or full commit hash, Windows version, installer or source build, and relevant non-sensitive configuration.
- **Impact**: what an attacker can do, which prerequisites are required, and whether the impact is local, on the same LAN, or remote.
- **Reproduction steps**: a minimal, reliable set of steps using your own test data wherever possible.
- **Redacted evidence**: necessary logs, screenshots or proof of concept. Remove access tokens, passwords, cookies, WebDAV credentials, private playlists, real channel addresses, personal information and any data that is not yours.
- **Optional information**: any suggested fix and whether or how you plan to disclose the issue, and whether you want credit.

Do not attach real user data, broadly abusable tooling or sensitive files unrelated to the reproduction. Maintainers may request additional information or offer a safer way to transfer material.

### How we handle reports

- This is a maintainer-run open-source project. We will make reasonable efforts to acknowledge, assess and fix reports, but we do not guarantee a fixed response or remediation time and currently do not offer a bug bounty.
- Maintainers will first confirm whether the report is in scope and may coordinate with upstream projects or GitHub.
- Please do not publish vulnerability details or exploit code before a fix and release are ready. We will discuss disclosure timing with you and, where appropriate, give credit through a GitHub Security Advisory, release notes or acknowledgments (only with your consent). We will respect a request for anonymity.
- If a report is out of scope, we will try to explain why and suggest the relevant upstream or service provider where possible.
- Please submit reports privately so we can assess and address them without interference.

### Supported versions

Security fixes target the latest supported stable release and will be included in future versions on `main`. Currently the latest v1.1.x stable patch release is supported; the project does not promise separate security updates for older versions.

Please first check whether the issue still occurs on the latest release or `main`. Include the versions you tested in your report. Prefer official builds from this repository's GitHub Releases and verify their signature and source.

### In scope

The following are examples, not an exhaustive list, of security issues we care about in this project's code and official release process:

- Arbitrary code execution, command injection, path traversal, arbitrary file read/write or out-of-bounds access in SrcBox triggered by malicious or untrusted playlists, EPG data, media metadata, HTTP responses, subtitles, images, update data or similar input.
- Web Remote authentication or authorization bypass, unauthorized player control, cross-site scripting (XSS), cross-site request forgery (CSRF), DNS rebinding, certificate or private-key disclosure, access-token or plaintext-password leakage, and incomplete log redaction.
- Permission bypass, credential disclosure, sensitive-information leakage or insecure data transmission in local APIs, remote control, screenshots, recording, WebDAV, voice, update or diagnostic features.
- Supply-chain issues in official build, release or update processes, such as bypassing source or signature verification, workflow permission abuse, tampered build artifacts or leaked release credentials.
- Script injection or sensitive-information leakage in the source code of the official documentation site.
- Unintended disclosure of user configuration or private data, such as sending credentials, settings, history or logs to a service the user did not configure.

Reports about a third-party library are welcome when the issue is exploitable through SrcBox's usage or integration code; please describe the concrete exploit path.

### Out of scope

- Purely upstream vulnerabilities in libmpv, mpv, FFmpeg, .NET, Windows, browsers, routers, IPTV gateways or other third-party components. Report these upstream first; if SrcBox's integration makes the impact worse, feel free to let us know.
- Issues in IPTV, M3U/EPG, AppleCMS VOD endpoints, Douban, WebDAV, proxies, gateways or other third-party services configured by users. The project does not control or warrant those services or their content.
- Issues affecting only unsupported older versions, already-fixed issues that can be resolved by upgrading, or purely theoretical reports without a realistic security impact.
- Missing hardening headers that have no security impact, general best-practice suggestions, or routine dependency-version notices unless an exploitable impact in this project is demonstrated.
- Spam, social engineering, phishing, stress testing or denial of service against third parties or public networks, physical attacks, and attacks that require an attacker to already have administrator access to the device or the ability to modify the application files.
- Testing that violates applicable law, third-party terms of service or the boundaries in this policy.

### Good-faith research boundaries

We welcome security research conducted lawfully and in good faith, but this policy **does not authorize** testing any third-party system, account, network or data. Please respect these boundaries:

- Test only SrcBox instances, test data and environments that you own or are explicitly authorized to manage.
- Do not access, modify, delete or publish other people's data, persist on others' devices, expand your access, move laterally or profit from a vulnerability.
- Do not conduct denial-of-service testing, automated large-scale scanning, spam, social engineering, phishing or interference with public networks and third-party services.
- If testing could affect real users, third-party services or data safety, stop and contact maintainers privately first.
- Give the project reasonable time to assess and fix the issue, and do not publicly disclose details before a coordinated disclosure date.

If testing causes data exposure, service disruption or other harm, stop immediately and notify maintainers privately.

### Security guidance for users

- Install SrcBox only from official GitHub Releases. Do not use unknown, repackaged builds or versions that ask you to disable security software.
- If you enable Web Remote, read [Security settings](https://srcbox.top/en/guide/web-remote#security-settings). Use it only on trusted local networks, enable access-password protection and prefer HTTPS; do not expose the port directly to the public Internet.
- Do not paste passwords, access tokens, cookies, WebDAV credentials, private playlists, real channel addresses or personal information into public issues, logs or screenshots. Redact logs before sharing them.
- Keep Windows and relevant dependencies updated, and use only lawful content sources you are authorized to access.
