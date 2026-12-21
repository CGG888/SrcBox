# 路线图 (Roadmap)

SrcBox 源匣致力于持续提升 IPTV 观看体验。本页以当前已发布的 **v1.1.26** 为基线，随版本持续更新；进行中与未来计划可能随实际开发调整。

## <span style="font-size:1.2em">✨</span> 已完成

### 核心播放与回看

<span style="color:#22c55e">✔</span> **FCC 极速切台** - 毫秒级频道切换，针对 IPTV 深度优化<br>
<span style="color:#22c55e">✔</span> **M3U 播放列表** - 支持本地/远程列表、UTF-8/GB18030 编码与 `#EXTINF` 扩展属性<br>
<span style="color:#22c55e">✔</span> **M3U 二进制缓存** - ETag/Last-Modified 验证，减少重复下载、加速列表加载<br>
<span style="color:#22c55e">✔</span> **EPG 电子节目单** - 解析 XMLTV（含 `.gz`），支持多源渐进加载、智能频道匹配与多渠道节目单<br>
<span style="color:#22c55e">✔</span> **EPG 时间轴** - 窗口底栏与全屏浮层展示节目段、播出进度与直播/回看/时移/预约状态；悬停查看详情，点击节目段或刻度快速跳转，直播状态芯片可一键回到直播<br>
<span style="color:#22c55e">✔</span> **频道回看 (Catchup)** - 模板自动生成回放 URL，支持 Kodi/APTV 等常用占位符、回看格式预设与 `rtp2httpd` 回看；RTSP 单播回看可拖动进度<br>
<span style="color:#22c55e">✔</span> **时移 (Time-Shift)** - 实时拖动回看直播历史，快进快退限制在节目边界与当前缓冲窗口内<br>
<span style="color:#22c55e">✔</span> **HTTP/RTSP 请求头** - 自定义 User-Agent、Referer、Cookie，RTSP 支持 TCP/UDP/HTTP 隧道与标准认证<br>
<span style="color:#22c55e">✔</span> **字幕与音轨** - 内嵌字幕切换，首选音轨与字幕语言设置<br>
<span style="color:#22c55e">✔</span> **频道管理** - 分组、搜索、收藏、历史与分组排序，支持 R/T 能力标识

### 播放优化与稳定性

<span style="color:#22c55e">✔</span> **硬件解码** - D3D11VA/DXVA2/NVDEC/软件自动切换<br>
<span style="color:#22c55e">✔</span> **去交错处理** - 1080i/720i 优化，支持 yadif/bwdif 算法与场序选择<br>
<span style="color:#22c55e">✔</span> **音频设置** - 音量增益、最大音量与音频延迟<br>
<span style="color:#22c55e">✔</span> **倍速播放** - 时移/回看/点播支持 0.5×～5.0× 倍速与音高校正，直播禁用倍速<br>
<span style="color:#22c55e">✔</span> **连接预热** - 预先建立连接，加速频道切换<br>
<span style="color:#22c55e">✔</span> **起播与弱网恢复** - 启动后延迟恢复上次频道；回看/时移无画面时自动重建会话重试；支持 `224.0.0.0/4` 全段组播识别，换台释放旧连接并在单源失败时重建重试<br>
<span style="color:#22c55e">✔</span> **播放记忆与防误触** - 可分别记住上次使用的列表、每个列表的最后频道与每频道选用的源；支持单击/双击换台，全屏下鼠标静止后自动隐藏光标<br>
<span style="color:#22c55e">✔</span> **诊断日志** - 实时调试窗口与 mpv 日志按实例分文件保存并轮换，支持 F1 一键导出日志包，便于定位播放问题

### 频道浏览与多屏

<span style="color:#22c55e">✔</span> **播放器内频道浏览** - 顶部「浏览」直接在当前播放区打开六宫格（2×3）或九宫格（3×3），可选择浏览范围与停留方式，点击任意画面立即播放对应频道<br>
<span style="color:#22c55e">✔</span> **轮转预览** - 仅用 1 路预览解码器依次遍历完整频道列表，已浏览格保留最近画面；每格停留 1～30 秒，失败频道独立冷却重试，全部失败自动回退缩略图轮转；当前格默认出声并可独立调节音量<br>
<span style="color:#22c55e">✔</span> **实时同看** - 每个可见格独立解码并持续播放，画面始终静音；可选开启「悬停声音」，仅悬停格由独立纯音频解码器出声，移开即停并带防抖与独立音量<br>
<span style="color:#22c55e">✔</span> **频道快照预览** - 鼠标悬停频道列表即可查看实时快照，支持自定义预览尺寸（需 rtp2httpd 支持 `X-Request-Snapshot`）<br>
<span style="color:#22c55e">✔</span> **多屏播放** - 支持 4/6/9 屏幕同时观看，数字键快速选择

### 录制与提醒

<span style="color:#22c55e">✔</span> **本地录播** - 直接录制到本地磁盘，支持录制列表管理与完成通知<br>
<span style="color:#22c55e">✔</span> **WebDAV 上传** - 录制完成后自动上传到 WebDAV 服务器，支持上传队列与失败重试<br>
<span style="color:#22c55e">✔</span> **预约录制** - 前台/后台双模式，支持自定义时长或定时自动停止<br>
<span style="color:#22c55e">✔</span> **预约提醒** - 节目到点弹出通知，支持仅提醒、自动播放策略与倒计时

### 点播资源

<span style="color:#22c55e">✔</span> **自建采集站聚合** - 用户可自行添加 AppleCMS JSON/XML 采集站，支持多站聚合搜索、分类筛选、分页加载、去重与多线路选集<br>
<span style="color:#22c55e">✔</span> **豆瓣评分与资料** - 评分、类型、地区、导演、演员与简介补全，支持直连或用户自定义数据/图片代理，图片失败自动回退原图<br>
<span style="color:#22c55e">✔</span> **分类与排行榜** - 支持站点动态分类筛选与豆瓣电影 TOP250，榜单卡片可回到已添加站点中搜索片名<br>
<span style="color:#22c55e">✔</span> **观看历史与续播** - 海报卡片展示观看进度、集数、更新时间与简介；多源、多线路可回退，支持按集续播与浏览器兜底<br>
<span style="color:#22c55e">✔</span> **点播播放增强** - 支持 0.5×～5.0× 倍速、可选自动连播、上一集/下一集，以及按剧集保存跳过片头片尾<br>
<span style="color:#22c55e">✔</span> **默认关闭与安全边界** - 点播默认关闭，启用前需确认风险须知；默认使用浏览器打开站点播放页，内置直链播放需用户主动选择合法来源，项目不内置、不提供、不推荐任何采集站

### 界面与交互

<span style="color:#22c55e">✔</span> **深色/浅色主题** - 适配 Windows 10/11，全屏与各浮层配色统一<br>
<span style="color:#22c55e">✔</span> **单窗口全屏** - 主窗口自身进入全屏，悬浮控制条、EPG 时间轴与抽屉等浮层保持可用<br>
<span style="color:#22c55e">✔</span> **侧边抽屉** - 频道列表（右）、EPG（左）与点播资源抽屉，按需展开或收起<br>
<span style="color:#22c55e">✔</span> **精简模式** - 紧凑窗口形态，适合小屏观看<br>
<span style="color:#22c55e">✔</span> **系统托盘** - 常驻托盘图标与快速操作菜单，关闭模式可记忆<br>
<span style="color:#22c55e">✔</span> **快捷键支持** - 完整的键盘快捷键与快捷键帮助窗口<br>
<span style="color:#22c55e">✔</span> **播放信息浮层** - 在标题栏与画面顶部显示播放类型、频道/片名、节目/集数与来源，可设置定时隐藏、始终显示或始终隐藏

### 远程控制与语音

<span style="color:#22c55e">✔</span> **Web 远程控制** - 提供标准遥控盘与完整控制界面，可管理播放、频道、EPG、源、预约与录制，界面选择自动记忆<br>
<span style="color:#22c55e">✔</span> **HTTPS 与 PWA** - 同一端口同时提供 HTTP 与 HTTPS，内置自签证书自动签发与续期；页面可安装到手机主屏幕独立运行。详见 [HTTPS 与证书](./web-remote#https-与证书)<br>
<span style="color:#22c55e">✔</span> **本机离线语音遥控** - 手机遥控页面分片上传录音，下载离线模型后在本机完成识别；可用自然语言换台、调音量、控制播放、查询 EPG 或回看带日期时间的节目，并支持语音回读，音频与识别结果不上传云端<br>
<span style="color:#22c55e">✔</span> **Siri 与安卓助手接入** - 内置本地 `/api/voice` 接口，可通过苹果快捷指令或安卓助手/自动化应用发送自然语言或固定动作，返回可朗读结果；语音词表包可独立更新与校验<br>
<span style="color:#22c55e">✔</span> **多语言** - 简体中文、繁體中文、English、Русский

### 网关发现与源管理

<span style="color:#22c55e">✔</span> **局域网网关发现** - 顶部「发现」可扫描私有网段与常见端口，识别 `rtp2httpd` 与 OmniIPTV_Engine，验证可播放 M3U 后导入为普通远程源；支持手动地址与重新扫描<br>
<span style="color:#22c55e">✔</span> **网关凭据保护** - 受保护的 `rtp2httpd` 逐条验证并支持加密保存访问令牌，凭据不进入日志与列表缓存；不索取 OmniIPTV 管理员令牌<br>
<span style="color:#22c55e">✔</span> **源健康检测** - 后台 HTTP HEAD 探测，实时显示源健康状态<br>
<span style="color:#22c55e">✔</span> **源状态指示器** - 频道列表显示绿色/红色椭圆状态，可快速识别可用源<br>
<span style="color:#22c55e">✔</span> **右键源菜单** - 查看所有源的健康状态、延迟并手动切换源<br>
<span style="color:#22c55e">✔</span> **自动换源与降级** - 主源失败时自动切换下一源或健康备用源

## <span style="font-size:1.2em">🚧</span> 进行中

<span style="color:#f59e0b">⚙</span> **预约通知入场动效** - 在现有通知淡出基础上，完善淡入与滑入的入场动画

## <span style="font-size:1.2em">📌</span> 未来计划

<span style="color:#6b7280">○</span> **RSS 点播源** - 让用户自行配置的 RSS 订阅源也能参与点播检索与浏览，当前版本会提示暂不支持<br>
<span style="color:#6b7280">○</span> **云端录制 (PVR)** - 连接远程存储直接进行节目录制<br>
<span style="color:#6b7280">○</span> **回看模板扩展** - 支持 `{catchup-id}` 等更多源端占位符，提升不同回看服务的兼容性<br>
<span style="color:#6b7280">○</span> **播放链路优化** - 继续降低切台延迟，优化弱网与高负载场景的稳定性<br>
<span style="color:#6b7280">○</span> **测试体系扩展** - 继续补齐播放状态机、录播索引、EPG 同步等单元测试<br>
<span style="color:#6b7280">○</span> **录播体验增强** - 完善录制中信息同步、远端元数据一致性与跨设备管理
