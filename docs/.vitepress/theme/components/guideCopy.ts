import type { HomeLocale } from './homeCopy'

export interface GuideFeature {
  icon: string
  accent: 'mint' | 'sky' | 'violet' | 'rose'
  title: string
  tag: string
  purpose: string
  usage: string
  note: string
  link: string
  linkText: string
}

export interface GuideStep {
  label: string
  icon: string
  title: string
  description: string
  link: string
  linkText: string
}

export interface GuideCopy {
  hero: {
    eyebrow: string
    titleA: string
    titleB: string
    lead: string
    primary: string
    secondary: string
    meta: string[]
  }
  startTitle: string
  startEyebrow: string
  startLead: string
  steps: GuideStep[]
  featuresTitle: string
  featuresEyebrow: string
  featuresLead: string
  labels: { purpose: string; usage: string; note: string }
  features: GuideFeature[]
  resourcesTitle: string
  resources: { icon: string; title: string; description: string; href: string; external?: boolean }[]
  noticeTitle: string
  notice: string
}

export function guideHref(locale: HomeLocale, page = ''): string {
  const prefix = locale === 'zh' ? '/guide' : `/${locale}/guide`
  return page ? `${prefix}/${page}` : `${prefix}/`
}

export function downloadHref(locale: HomeLocale): string {
  return locale === 'zh' ? '/download/' : `/${locale}/download/`
}

const zh: GuideCopy = {
  hero: {
    eyebrow: '使用指南 · USER GUIDE',
    titleA: '从第一次打开',
    titleB: '到熟练使用 SrcBox',
    lead: '按使用场景整理每个功能的用途、操作方式与注意事项，帮助你在直播、回看时移、录制、多屏、Web 遥控与点播之间快速上手。',
    primary: '下载最新版本',
    secondary: '查看功能特性',
    meta: ['直播播放', '回看与时移', '预约录制', '多屏同看', 'Web 遥控', '点播资源', '语音控制'],
  },
  startEyebrow: '快速开始',
  startTitle: '四步开始使用',
  startLead: '准备好合法的播放列表后，几分钟内即可完成首次播放；后续可按需补充 EPG、录制与远程控制。',
  steps: [
    { label: '01', icon: 'download', title: '下载安装', description: '从 Releases 下载安装包或便携版，按向导完成安装并启动 SrcBox。', link: '', linkText: '前往下载页' },
    { label: '02', icon: 'list', title: '配置播放源', description: '在「频道」中添加本地或远程 M3U 列表，选择分组、搜索或收藏想看的频道。', link: 'introduction', linkText: '查看项目介绍' },
    { label: '03', icon: 'calendar', title: '配置 EPG（可选）', description: '添加 XMLTV 节目单（支持 .gz 与多源），自动匹配频道后即可查看节目单与回看入口。', link: 'epg', linkText: 'EPG 配置说明' },
    { label: '04', icon: 'play', title: '开始观看', description: '选择频道播放，按需使用回看、时移、多屏、预约录制或 Web 遥控等功能。', link: 'features', linkText: '浏览功能特性' },
  ],
  featuresEyebrow: '功能说明',
  featuresTitle: '每个功能做什么、怎么用、要注意什么',
  featuresLead: '点击卡片右下角链接可进入对应章节查看完整参数、截图与示例。',
  labels: { purpose: '用途', usage: '使用方式', note: '注意事项' },
  features: [
    {
      icon: 'tv', accent: 'mint', title: '直播播放与频道管理', tag: '直播',
      purpose: '播放 M3U/本地列表中的直播频道，支持分组、搜索、收藏、历史、源记忆与健康自动降级。',
      usage: '在「频道」添加列表后选择频道播放；可在右键菜单切换同一频道的多个源，系统会记住你选用的源。',
      note: '请只使用你有权访问的合法播放源；列表缓存默认 12 小时，可在设置中强制刷新。',
      link: 'introduction', linkText: '频道与播放说明',
    },
    {
      icon: 'calendar', accent: 'sky', title: 'EPG 节目单', tag: '节目单',
      purpose: '解析 XMLTV 节目单，展示当前/后续节目、时间轴进度，并作为回看、预约与录制的入口。',
      usage: '配置 EPG 地址后等待解析完成；点击节目段可回看或预约，底部时间轴支持快速跳转。',
      note: '频道与节目按 tvg-id/名称智能匹配，匹配不准确时可调整 EPG 源或频道标识。',
      link: 'epg', linkText: 'EPG 详细说明',
    },
    {
      icon: 'history', accent: 'violet', title: '回看与时移', tag: '回看 · 时移',
      purpose: '回看已播节目，时移拖动直播历史；每个播放源使用各自对应的回看标签，避免跨源误用。',
      usage: '在 EPG 点击已播节目进入回看，或开启时移后拖动进度条；切换源后回看/时移会自动改用当前源的标签。',
      note: '源没有回看标签且未配置全局模板时无法回看；时移范围受源端窗口限制，rtp2httpd 源会自动使用 playseek。',
      link: 'catchup-timeshift', linkText: '回看与时移说明',
    },
    {
      icon: 'grid', accent: 'sky', title: '多屏播放', tag: '多屏',
      purpose: '在同一窗口同时播放 4 / 6 / 9 路频道，适合体育赛事或监控场景。',
      usage: '在「播放」菜单选择多屏布局，再为每个格子指定频道；可单独静音或切换布局。',
      note: '多路同时解码会显著增加 CPU/GPU 与带宽占用，建议配合硬件解码并控制同屏路数。',
      link: 'multiscreen', linkText: '多屏播放说明',
    },
    {
      icon: 'clock', accent: 'mint', title: '预约与录制', tag: '录制',
      purpose: '为节目设置提醒、前台/后台预约录制，并可将录制文件上传到 WebDAV。',
      usage: '在 EPG 节目上预约提醒或录制，到点后自动弹窗/录制；录制列表可回放与管理文件。',
      note: '录制需要保持应用运行与足够磁盘空间；预约时间以本机时钟为准，请确保系统时间准确。',
      link: 'reminder', linkText: '预约与录制说明',
    },
    {
      icon: 'globe', accent: 'rose', title: 'Web 远程控制', tag: '远程',
      purpose: '在同一局域网用手机或电脑浏览器控制播放器，并内置点播搜索、详情、选集与 Web 播放器。',
      usage: '在设置中启用 Web 遥控后访问页面；同一端口支持 HTTP/HTTPS 与 PWA 安装。可控制播放、切换频道与源，也可搜索点播、选择片源/线路/集数、播放并同步观看进度。',
      note: '首次 HTTPS 使用需按页面提示安装证书；远程点播的浏览器播放依赖 HLS/FLV/TS 等格式支持，部分编码或 DRM 流需改用桌面端；建议设置访问密码并仅在可信局域网使用。',
      link: 'web-remote', linkText: 'Web 遥控详细说明',
    },
    {
      icon: 'film', accent: 'violet', title: '点播资源', tag: '点播',
      purpose: '聚合多个自配点播站点进行搜索、分类、榜单、详情与播放，支持历史续播、来源测速、清晰度与跳过片头片尾。',
      usage: '先在设置中启用点播并确认使用须知，再配置站点；在点播面板搜索或浏览榜单，进入详情选择来源/线路/集数后播放。内置播放与浏览器播放共享观看进度。',
      note: '点播默认关闭，项目不内置任何站点；详情测速基于真实播放列表与首分片；浏览器无法解码 H.265/AC3 等编码时请切换线路或使用桌面端播放。',
      link: 'features', linkText: '查看功能特性',
    },
    {
      icon: 'mic', accent: 'mint', title: '语音控制', tag: '语音',
      purpose: '通过 Siri 快捷指令或安卓语音助手免提切换频道、搜索与播放。',
      usage: '按对应文档在手机端创建快捷指令/自定义命令，指向 SrcBox Web 遥控地址即可。',
      note: '手机与运行 SrcBox 的电脑需在同一局域网；若启用访问密码需在快捷指令中携带。',
      link: 'apple-voice-control', linkText: '苹果语音控制',
    },
    {
      icon: 'sliders', accent: 'sky', title: 'HTTP/RTSP Header 与网络', tag: '网络',
      purpose: '自定义 User-Agent、Referer、Cookie 等请求头，支持 RTSP 传输模式、代理与超时/缓存调节。',
      usage: '在设置对应页面填写请求头与播放参数，保存后对后续加载生效；播放器与 Web 代理会使用配置的请求头。',
      note: '错误的 Header 可能导致 403/无法播放，修改前建议记录可用配置；点播播放代理目前仅支持 HTTP 代理。',
      link: 'http-headers', linkText: 'Header 配置说明',
    },
    {
      icon: 'camera', accent: 'rose', title: '频道快照预览', tag: '预览',
      purpose: '在不切换主画面的情况下快速预览频道当前画面，辅助选台。',
      usage: '在频道列表悬停或打开预览面板即可查看快照，点击即可切到该频道。',
      note: '预览会额外占用解码与网络资源，低配设备建议关闭或减少预览数量。',
      link: 'channel-preview', linkText: '频道快照说明',
    },
    {
      icon: 'keyboard', accent: 'violet', title: '快捷键与个性化', tag: '操作',
      purpose: '键盘快捷键、多语言、主题与最小化模式等个性化设置，提升日常操作效率。',
      usage: '在「快捷键」章节查看默认按键；语言、主题与界面模式在设置中调整，F1 可导出诊断日志。',
      note: '部分快捷键在输入框或全屏浮层中不生效；遇到异常先查看诊断日志与 FAQ。',
      link: 'keyboard-shortcuts', linkText: '键盘快捷键',
    },
  ],
  resourcesTitle: '更多文档与资源',
  resources: [
    { icon: 'book', title: '功能特性', description: '完整功能清单与说明', href: 'features' },
    { icon: 'sliders', title: '配置说明', description: '全部设置项与参数含义', href: 'configuration' },
    { icon: 'help', title: '常见问题', description: '常见故障与排查方法', href: 'faq' },
    { icon: 'map', title: '路线图', description: '功能规划与进度', href: 'roadmap' },
    { icon: 'code', title: '技术架构', description: '项目结构与技术选型', href: 'architecture' },
    { icon: 'terminal', title: '开发指南', description: '环境搭建与编译运行', href: 'development' },
  ],
  noticeTitle: '使用前请留意',
  notice: 'SrcBox 不提供、不托管任何播放列表或影视内容，所有播放源与点播站点均由你自行配置并承担相应责任。请确保来源合法，并遵守当地法律法规。',
}

const en: GuideCopy = {
  hero: {
    eyebrow: 'USER GUIDE',
    titleA: 'From first launch',
    titleB: 'to everyday SrcBox',
    lead: 'A practical overview of every feature: what it is for, how to use it and what to watch out for across live TV, catch-up, recording, multi-screen, web remote and VOD.',
    primary: 'Download latest',
    secondary: 'Explore features',
    meta: ['Live TV', 'Catch-up', 'Recording', 'Multi-screen', 'Web remote', 'VOD', 'Voice control'],
  },
  startEyebrow: 'QUICK START',
  startTitle: 'Get started in four steps',
  startLead: 'With a legal playlist ready you can start watching in minutes; add EPG, recording and remote control whenever you need them.',
  steps: [
    { label: '01', icon: 'download', title: 'Install', description: 'Download the installer or portable build from Releases and follow the setup wizard.', link: '', linkText: 'Go to downloads' },
    { label: '02', icon: 'list', title: 'Add a playlist', description: 'Add a local or remote M3U playlist in Channels, then browse groups, search or favorite channels.', link: 'introduction', linkText: 'Read introduction' },
    { label: '03', icon: 'calendar', title: 'Set up EPG (optional)', description: 'Add an XMLTV guide (.gz supported) and let channel matching fill the program grid.', link: 'epg', linkText: 'EPG guide' },
    { label: '04', icon: 'play', title: 'Start watching', description: 'Play a channel and use catch-up, timeshift, multi-screen, recording or web remote as needed.', link: 'features', linkText: 'Feature overview' },
  ],
  featuresEyebrow: 'FEATURE GUIDE',
  featuresTitle: 'What each feature does, how to use it and what to know',
  featuresLead: 'Open the link on each card for full settings, screenshots and examples.',
  labels: { purpose: 'Purpose', usage: 'How to use', note: 'Notes' },
  features: [
    { icon: 'tv', accent: 'mint', title: 'Live TV & channels', tag: 'Live', purpose: 'Play live channels from M3U/local lists with groups, search, favorites, history, source memory and health fallback.', usage: 'Add a playlist in Channels and pick a channel; switch between variants from the context menu and SrcBox remembers your choice.', note: 'Only use sources you are allowed to access; playlist cache lasts 12 hours by default and can be refreshed manually.', link: 'introduction', linkText: 'Channels & playback' },
    { icon: 'calendar', accent: 'sky', title: 'EPG guide', tag: 'EPG', purpose: 'Parse XMLTV schedules, show now/next programs and act as the entry point for catch-up and reminders.', usage: 'Configure an EPG URL and wait for parsing; click a program to replay or schedule it and use the timeline to jump.', note: 'Channels are matched by tvg-id/name; adjust the EPG source or channel id when matching is off.', link: 'epg', linkText: 'EPG guide' },
    { icon: 'history', accent: 'violet', title: 'Catch-up & timeshift', tag: 'Archive', purpose: 'Replay past programs and scrub live history; every playback source uses its own catch-up tag.', usage: 'Click a past program in EPG or enable timeshift and drag the bar; switching sources automatically switches to that source\'s tag.', note: 'No archive is offered when a source has no tag and no global template is set; timeshift depth depends on the source window.', link: 'catchup-timeshift', linkText: 'Catch-up & timeshift' },
    { icon: 'grid', accent: 'sky', title: 'Multi-screen', tag: 'Multi', purpose: 'Watch 4, 6 or 9 channels at once in one window for sports or monitoring.', usage: 'Choose a layout from the Playback menu and assign channels to each tile.', note: 'Multiple streams raise CPU/GPU and bandwidth use; prefer hardware decoding and fewer tiles on low-end devices.', link: 'multiscreen', linkText: 'Multi-screen guide' },
    { icon: 'clock', accent: 'mint', title: 'Reminders & recording', tag: 'Record', purpose: 'Schedule reminders and foreground/background recordings, with optional WebDAV upload.', usage: 'Schedule a program from EPG; reminders pop up on time and recordings can be replayed or managed in the list.', note: 'Keep SrcBox running with enough disk space; scheduled times follow the local system clock.', link: 'reminder', linkText: 'Reminder guide' },
    { icon: 'globe', accent: 'rose', title: 'Web remote', tag: 'Remote', purpose: 'Control playback from a phone/PC browser on your LAN, including VOD search, details, episode picker and a built-in web player.', usage: 'Enable Web Remote in settings and open the page; one port serves HTTP/HTTPS and PWA install. Control playback or search VOD, pick source/line/episode and resume progress.', note: 'HTTPS requires installing the certificate on first use; browser VOD playback depends on HLS/FLV/TS support and some codecs or DRM need the desktop player.', link: 'web-remote', linkText: 'Web remote guide' },
    { icon: 'film', accent: 'violet', title: 'VOD sources', tag: 'VOD', purpose: 'Aggregate self-configured VOD sites for search, categories, rankings, details and playback with resume, speed tests, quality levels and skip intro/outro.', usage: 'Enable VOD and accept the notice, configure sites, then search or browse rankings, choose source/line/episode and play. Built-in and browser playback share watch progress.', note: 'VOD is off by default and no sites are bundled; browser playback cannot decode H.265/AC3 and should fall back to another line or desktop.', link: 'features', linkText: 'Feature overview' },
    { icon: 'mic', accent: 'mint', title: 'Voice control', tag: 'Voice', purpose: 'Hands-free channel switching and search through Siri Shortcuts or the Android assistant.', usage: 'Create a shortcut/custom command on the phone pointing to the SrcBox web remote address.', note: 'Phone and PC must share a LAN; include the access password in the shortcut when enabled.', link: 'apple-voice-control', linkText: 'Apple voice control' },
    { icon: 'sliders', accent: 'sky', title: 'HTTP/RTSP headers & network', tag: 'Network', purpose: 'Customize User-Agent, Referer, Cookie and other headers, RTSP transport, proxy and timeout/cache options.', usage: 'Fill in headers and playback parameters in settings; both the player and web proxy apply them.', note: 'A wrong header can cause 403 or playback failure; the VOD playback proxy currently supports HTTP proxies only.', link: 'http-headers', linkText: 'Header guide' },
    { icon: 'camera', accent: 'rose', title: 'Channel snapshot preview', tag: 'Preview', purpose: 'Preview what a channel is showing without switching the main picture.', usage: 'Hover a channel or open the preview panel to view a snapshot, then click to switch.', note: 'Previews consume extra decoding and network resources; disable or limit them on low-end devices.', link: 'channel-preview', linkText: 'Channel preview guide' },
    { icon: 'keyboard', accent: 'violet', title: 'Shortcuts & personalization', tag: 'Controls', purpose: 'Keyboard shortcuts, languages, themes and minimal mode for efficient daily use.', usage: 'Check the shortcuts page for default keys; adjust language/theme in settings and press F1 for diagnostics.', note: 'Some shortcuts are inactive while typing or in fullscreen overlays; check logs and FAQ when something misbehaves.', link: 'keyboard-shortcuts', linkText: 'Keyboard shortcuts' },
  ],
  resourcesTitle: 'More documentation',
  resources: [
    { icon: 'book', title: 'Features', description: 'Full feature list', href: 'features' },
    { icon: 'sliders', title: 'Configuration', description: 'All settings explained', href: 'configuration' },
    { icon: 'help', title: 'FAQ', description: 'Common problems and fixes', href: 'faq' },
    { icon: 'map', title: 'Roadmap', description: 'Plans and progress', href: 'roadmap' },
    { icon: 'code', title: 'Architecture', description: 'Project structure and stack', href: 'architecture' },
    { icon: 'terminal', title: 'Development', description: 'Build and run locally', href: 'development' },
  ],
  noticeTitle: 'Before you start',
  notice: 'SrcBox does not provide or host any playlists or media. All live and VOD sources are configured by you and you are responsible for using legal sources.',
}

const zhTw: GuideCopy = {
  ...zh,
  hero: {
    ...zh.hero,
    eyebrow: '使用指南 · USER GUIDE',
    titleA: '從第一次開啟',
    titleB: '到熟練使用 SrcBox',
    lead: '依使用情境整理每項功能的用途、操作方式與注意事項，協助你在直播、回看時移、錄製、多屏、Web 遙控與點播之間快速上手。',
    primary: '下載最新版本',
    secondary: '查看功能特色',
    meta: ['直播播放', '回看與時移', '預約錄製', '多屏同看', 'Web 遙控', '點播資源', '語音控制'],
  },
  startEyebrow: '快速開始', startTitle: '四步開始使用',
  startLead: '準備好合法的播放清單後，幾分鐘內即可完成首次播放；後續可依需求補充 EPG、錄製與遠端控制。',
  steps: [
    { label: '01', icon: 'download', title: '下載安裝', description: '從 Releases 下載安裝包或可攜版，依向導完成安裝並啟動 SrcBox。', link: '', linkText: '前往下載頁' },
    { label: '02', icon: 'list', title: '設定播放源', description: '在「頻道」新增本機或遠端 M3U 清單，選擇分組、搜尋或收藏想看的頻道。', link: 'introduction', linkText: '查看專案介紹' },
    { label: '03', icon: 'calendar', title: '設定 EPG（可選）', description: '新增 XMLTV 節目單（支援 .gz 與多來源），自動匹配頻道後即可查看節目單與回看入口。', link: 'epg', linkText: 'EPG 設定說明' },
    { label: '04', icon: 'play', title: '開始觀看', description: '選擇頻道播放，依需求使用回看、時移、多屏、預約錄製或 Web 遙控等功能。', link: 'features', linkText: '瀏覽功能特色' },
  ],
  featuresEyebrow: '功能說明', featuresTitle: '每項功能做什麼、怎麼用、要注意什麼',
  featuresLead: '點擊卡片右下角連結可進入對應章節查看完整參數、截圖與範例。',
  labels: { purpose: '用途', usage: '使用方式', note: '注意事項' },
  features: zh.features.map((f) => ({
    ...f,
    purpose: f.purpose
      .replace('播放 M3U/本地列表中的直播频道，支持分组、搜索、收藏、历史、源记忆与健康自动降级。', '播放 M3U/本機清單中的直播頻道，支援分組、搜尋、收藏、歷史、來源記憶與健康自動降級。')
      .replace('解析 XMLTV 节目单，展示当前/后续节目、时间轴进度，并作为回看、预约与录制的入口。', '解析 XMLTV 節目單，顯示目前/後續節目、時間軸進度，並作為回看、預約與錄製的入口。')
      .replace('回看已播节目，时移拖动直播历史；每个播放源使用各自对应的回看标签，避免跨源误用。', '回看已播節目，時移拖動直播歷史；每個播放來源使用各自對應的回看標籤，避免跨來源誤用。')
      .replace('在同一窗口同时播放 4 / 6 / 9 路频道，适合体育赛事或监控场景。', '在同一視窗同時播放 4 / 6 / 9 路頻道，適合體育賽事或監控場景。')
      .replace('为节目设置提醒、前台/后台预约录制，并可将录制文件上传到 WebDAV。', '為節目設定提醒、前景/背景預約錄製，並可將錄製檔案上傳到 WebDAV。')
      .replace('在同一局域网用手机或电脑浏览器控制播放器，并内置点播搜索、详情、选集与 Web 播放器。', '在同一區域網路用電腦或手機瀏覽器控制播放器，並內建點播搜尋、詳情、選集與 Web 播放器。')
      .replace('聚合多个自配点播站点进行搜索、分类、榜单、详情与播放，支持历史续播、来源测速、清晰度与跳过片头片尾。', '聚合多個自配點播站點進行搜尋、分類、榜單、詳情與播放，支援歷史續播、來源測速、清晰度與跳過片頭片尾。')
      .replace('通过 Siri 快捷指令或安卓语音助手免提切换频道、搜索与播放。', '透過 Siri 捷徑或 Android 語音助理免持切換頻道、搜尋與播放。')
      .replace('自定义 User-Agent、Referer、Cookie 等请求头，支持 RTSP 传输模式、代理与超时/缓存调节。', '自訂 User-Agent、Referer、Cookie 等請求標頭，支援 RTSP 傳輸模式、代理與逾時/快取調整。')
      .replace('在不切换主画面的情况下快速预览频道当前画面，辅助选台。', '在不切換主畫面的情況下快速預覽頻道目前畫面，輔助選台。')
      .replace('键盘快捷键、多语言、主题与最小化模式等个性化设置，提升日常操作效率。', '鍵盤快捷鍵、多語言、主題與最小化模式等個人化設定，提升日常操作效率。'),
    usage: f.usage
      .replace('在「频道」添加列表后选择频道播放；可在右键菜单切换同一频道的多个源，系统会记住你选用的源。', '在「頻道」新增清單後選擇頻道播放；可在右鍵選單切換同一頻道的多個來源，系統會記住你選用的來源。')
      .replace('配置 EPG 地址后等待解析完成；点击节目段可回看或预约，底部时间轴支持快速跳转。', '設定 EPG 位址後等待解析完成；點擊節目段可回看或預約，底部時間軸支援快速跳轉。')
      .replace('在 EPG 点击已播节目进入回看，或开启时移后拖动进度条；切换源后回看/时移会自动改用当前源的标签。', '在 EPG 點擊已播節目進入回看，或開啟時移後拖動進度條；切換來源後回看/時移會自動改用目前來源的標籤。')
      .replace('在「播放」菜单选择多屏布局，再为每个格子指定频道；可单独静音或切换布局。', '在「播放」選單選擇多屏佈局，再為每個格子指定頻道；可單獨靜音或切換佈局。')
      .replace('在 EPG 节目上预约提醒或录制，到点后自动弹窗/录制；录制列表可回放与管理文件。', '在 EPG 節目上預約提醒或錄製，到點後自動彈窗/錄製；錄製清單可回放與管理檔案。')
      .replace('在设置中启用 Web 遥控后访问页面；同一端口支持 HTTP/HTTPS 与 PWA 安装。可控制播放、切换频道与源，也可搜索点播、选择片源/线路/集数、播放并同步观看进度。', '在設定中啟用 Web 遙控後存取頁面；同一連接埠支援 HTTP/HTTPS 與 PWA 安裝。可控制播放、切換頻道與來源，也可搜尋點播、選擇片源/線路/集數、播放並同步觀看進度。')
      .replace('先在设置中启用点播并确认使用须知，再配置站点；在点播面板搜索或浏览榜单，进入详情选择来源/线路/集数后播放。内置播放与浏览器播放共享观看进度。', '先在設定中啟用點播並確認使用須知，再設定站點；在點播面板搜尋或瀏覽榜單，進入詳情選擇來源/線路/集數後播放。內建播放與瀏覽器播放共享觀看進度。')
      .replace('按对应文档在手机端创建快捷指令/自定义命令，指向 SrcBox Web 遥控地址即可。', '依對應文件在手機端建立捷徑/自訂命令，指向 SrcBox Web 遙控位址即可。')
      .replace('在设置对应页面填写请求头与播放参数，保存后对后续加载生效；播放器与 Web 代理会使用配置的请求头。', '在設定對應頁面填寫請求標頭與播放參數，儲存後對後續載入生效；播放器與 Web 代理會使用設定的請求標頭。')
      .replace('在频道列表悬停或打开预览面板即可查看快照，点击即可切到该频道。', '在頻道清單懸停或開啟預覽面板即可查看快照，點擊即可切到該頻道。')
      .replace('在「快捷键」章节查看默认按键；语言、主题与界面模式在设置中调整，F1 可导出诊断日志。', '在「快捷鍵」章節查看預設按鍵；語言、主題與介面模式在設定中調整，F1 可匯出診斷日誌。'),
    note: f.note
      .replace('请只使用你有权访问的合法播放源；列表缓存默认 12 小时，可在设置中强制刷新。', '請只使用你有權存取的合法播放來源；清單快取預設 12 小時，可在設定中強制重新整理。')
      .replace('频道与节目按 tvg-id/名称智能匹配，匹配不准确时可调整 EPG 源或频道标识。', '頻道與節目依 tvg-id/名稱智慧匹配，匹配不準確時可調整 EPG 來源或頻道識別。')
      .replace('源没有回看标签且未配置全局模板时无法回看；时移范围受源端窗口限制，rtp2httpd 源会自动使用 playseek。', '來源沒有回看標籤且未設定全域範本時無法回看；時移範圍受來源端視窗限制，rtp2httpd 來源會自動使用 playseek。')
      .replace('多路同时解码会显著增加 CPU/GPU 与带宽占用，建议配合硬件解码并控制同屏路数。', '多路同時解碼會顯著增加 CPU/GPU 與頻寬占用，建議搭配硬體解碼並控制同屏路數。')
      .replace('录制需要保持应用运行与足够磁盘空间；预约时间以本机时钟为准，请确保系统时间准确。', '錄製需要保持應用程式執行與足夠磁碟空間；預約時間以本機時鐘為準，請確保系統時間準確。')
      .replace('首次 HTTPS 使用需按页面提示安装证书；远程点播的浏览器播放依赖 HLS/FLV/TS 等格式支持，部分编码或 DRM 流需改用桌面端；建议设置访问密码并仅在可信局域网使用。', '首次 HTTPS 使用需依頁面提示安裝憑證；遠端點播的瀏覽器播放依賴 HLS/FLV/TS 等格式支援，部分編碼或 DRM 串流需改用桌面端；建議設定存取密碼並僅在可信區域網路使用。')
      .replace('点播默认关闭，项目不内置任何站点；详情测速基于真实播放列表与首分片；浏览器无法解码 H.265/AC3 等编码时请切换线路或使用桌面端播放。', '點播預設關閉，專案不內建任何站點；詳情測速基於真實播放清單與首分段；瀏覽器無法解碼 H.265/AC3 等編碼時請切換線路或使用桌面端播放。')
      .replace('手机与运行 SrcBox 的电脑需在同一局域网；若启用访问密码需在快捷指令中携带。', '手機與執行 SrcBox 的電腦需在同一區域網路；若啟用存取密碼需在捷徑中攜帶。')
      .replace('错误的 Header 可能导致 403/无法播放，修改前建议记录可用配置；点播播放代理目前仅支持 HTTP 代理。', '錯誤的 Header 可能導致 403/無法播放，修改前建議記錄可用設定；點播播放代理目前僅支援 HTTP 代理。')
      .replace('预览会额外占用解码与网络资源，低配设备建议关闭或减少预览数量。', '預覽會額外占用解碼與網路資源，低配裝置建議關閉或減少預覽數量。')
      .replace('部分快捷键在输入框或全屏浮层中不生效；遇到异常先查看诊断日志与 FAQ。', '部分快捷鍵在輸入框或全螢幕浮層中不生效；遇到異常先查看診斷日誌與 FAQ。'),
  })),
  resourcesTitle: '更多文件與資源',
  resources: zh.resources.map((r) => ({ ...r, title: r.title.replace('功能特性', '功能特色').replace('配置说明', '設定說明').replace('常见问题', '常見問題').replace('技术架构', '技術架構').replace('开发指南', '開發指南'), description: r.description.replace('全部设置项与参数含义', '全部設定項與參數含義').replace('常见故障与排查方法', '常見故障與排查方法').replace('项目结构与技术选型', '專案結構與技術選型').replace('环境搭建与编译运行', '環境搭建與編譯執行') })),
  noticeTitle: '使用前請留意',
  notice: 'SrcBox 不提供、不託管任何播放清單或影視內容，所有播放來源與點播站點均由你自行設定並承擔相應責任。請確保來源合法，並遵守當地法律法規。',
}

const ru: GuideCopy = {
  hero: {
    eyebrow: 'РУКОВОДСТВО',
    titleA: 'От первого запуска',
    titleB: 'до уверенной работы в SrcBox',
    lead: 'Практический обзор всех функций: назначение, как пользоваться и на что обратить внимание в прямом эфире, архиве, записи, мультиэкране, веб-пульте и VOD.',
    primary: 'Скачать последнюю версию',
    secondary: 'Возможности',
    meta: ['Прямой эфир', 'Архив и Timeshift', 'Запись', 'Мультиэкран', 'Веб-пульт', 'VOD', 'Голос'],
  },
  startEyebrow: 'БЫСТРЫЙ СТАРТ', startTitle: 'Четыре шага к началу', startLead: 'С готовым легальным плейлистом можно начать просмотр за несколько минут; EPG, запись и веб-пульт можно добавить позже.',
  steps: [
    { label: '01', icon: 'download', title: 'Установка', description: 'Скачайте установщик или портативную сборку из Releases и запустите SrcBox.', link: '', linkText: 'К загрузкам' },
    { label: '02', icon: 'list', title: 'Добавьте плейлист', description: 'В разделе «Каналы» добавьте локальный или удалённый M3U, затем используйте группы, поиск и избранное.', link: 'introduction', linkText: 'О проекте' },
    { label: '03', icon: 'calendar', title: 'Настройте EPG (опционально)', description: 'Добавьте XMLTV (.gz поддерживается) и сопоставьте каналы, чтобы видеть программу.', link: 'epg', linkText: 'Настройка EPG' },
    { label: '04', icon: 'play', title: 'Начните просмотр', description: 'Выберите канал и при необходимости используйте архив, timeshift, мультиэкран, запись или веб-пульт.', link: 'features', linkText: 'Все возможности' },
  ],
  featuresEyebrow: 'ОПИСАНИЕ ФУНКЦИЙ', featuresTitle: 'Что делает функция, как её использовать и о чём помнить', featuresLead: 'Перейдите по ссылке на карточке, чтобы увидеть параметры, скриншоты и примеры.',
  labels: { purpose: 'Назначение', usage: 'Как использовать', note: 'Примечания' },
  features: [
    { icon: 'tv', accent: 'mint', title: 'Прямой эфир и каналы', tag: 'Эфир', purpose: 'Воспроизведение каналов из M3U/локальных списков: группы, поиск, избранное, история, запоминание источника и резерв при сбое.', usage: 'Добавьте плейлист в «Каналах» и выберите канал; переключайте варианты в контекстном меню — выбор запомнится.', note: 'Используйте только легальные источники; кэш плейлиста по умолчанию 12 часов и обновляется вручную.', link: 'introduction', linkText: 'Каналы и воспроизведение' },
    { icon: 'calendar', accent: 'sky', title: 'Телепрограмма EPG', tag: 'EPG', purpose: 'Разбор XMLTV, отображение текущих и следующих передач, точка входа в архив и напоминания.', usage: 'Укажите URL EPG и дождитесь разбора; клик по передаче открывает архив или напоминание, шкала времени помогает переходить.', note: 'Каналы сопоставляются по tvg-id/имени; при ошибках настройте источник EPG или идентификатор канала.', link: 'epg', linkText: 'Подробнее об EPG' },
    { icon: 'history', accent: 'violet', title: 'Архив и Timeshift', tag: 'Архив', purpose: 'Просмотр прошедших передач и перемотка эфира; каждый источник использует собственную метку архива.', usage: 'Нажмите прошедшую передачу в EPG или включите timeshift и тяните шкалу; после смены источника метка меняется автоматически.', note: 'Без метки источника и глобального шаблона архив недоступен; глубина timeshift зависит от окна источника.', link: 'catchup-timeshift', linkText: 'Архив и Timeshift' },
    { icon: 'grid', accent: 'sky', title: 'Мультиэкран', tag: 'Мульти', purpose: 'Одновременный просмотр 4, 6 или 9 каналов в одном окне.', usage: 'Выберите раскладку в меню «Воспроизведение» и назначьте каналы ячейкам.', note: 'Несколько потоков повышают нагрузку на CPU/GPU и сеть; используйте аппаратное декодирование.', link: 'multiscreen', linkText: 'Мультиэкран' },
    { icon: 'clock', accent: 'mint', title: 'Напоминания и запись', tag: 'Запись', purpose: 'Напоминания и запись в фоне/на переднем плане с возможностью выгрузки на WebDAV.', usage: 'Запланируйте передачу из EPG; напоминания появляются вовремя, записи доступны в списке.', note: 'Приложение должно работать, нужно достаточно места на диске; время берётся из системных часов.', link: 'reminder', linkText: 'Напоминания' },
    { icon: 'globe', accent: 'rose', title: 'Веб-пульт', tag: 'Пульт', purpose: 'Управление с телефона/ПК в локальной сети, включая VOD-поиск, карточку, выбор серии и встроенный веб-плеер.', usage: 'Включите веб-пульт в настройках и откройте страницу; один порт обслуживает HTTP/HTTPS и PWA. Управляйте эфиром или ищите VOD, выбирайте источник/линию/серию.', note: 'Для HTTPS нужно установить сертификат; браузерный VOD зависит от HLS/FLV/TS, часть кодеков и DRM требует настольного плеера.', link: 'web-remote', linkText: 'Веб-пульт' },
    { icon: 'film', accent: 'violet', title: 'VOD-источники', tag: 'VOD', purpose: 'Агрегация настроенных VOD-сайтов: поиск, категории, рейтинги, карточка и просмотр с продолжением, тестом скорости, качеством и пропуском заставок.', usage: 'Включите VOD и примите уведомление, настройте сайты, затем ищите или смотрите рейтинги, выбирайте источник/линию/серию.', note: 'VOD по умолчанию выключен, сайты не встроены; браузер не декодирует H.265/AC3 — выберите другую линию или настольный плеер.', link: 'features', linkText: 'Возможности' },
    { icon: 'mic', accent: 'mint', title: 'Голосовое управление', tag: 'Голос', purpose: 'Переключение каналов и поиск через Siri Shortcuts или голосового помощника Android.', usage: 'Создайте команду на телефоне, указывающую на адрес веб-пульта SrcBox.', note: 'Телефон и ПК должны быть в одной сети; при пароле укажите его в команде.', link: 'apple-voice-control', linkText: 'Apple голос' },
    { icon: 'sliders', accent: 'sky', title: 'HTTP/RTSP заголовки и сеть', tag: 'Сеть', purpose: 'Настройка User-Agent, Referer, Cookie, режима RTSP, прокси и таймаутов/кэша.', usage: 'Заполните заголовки и параметры в настройках; плеер и веб-прокси применяют их при загрузке.', note: 'Неверный заголовок вызывает 403; прокси воспроизведения VOD поддерживает только HTTP.', link: 'http-headers', linkText: 'Заголовки' },
    { icon: 'camera', accent: 'rose', title: 'Превью канала', tag: 'Превью', purpose: 'Быстрый просмотр кадра канала без переключения основного изображения.', usage: 'Наведите курсор на канал или откройте панель превью, затем кликните для перехода.', note: 'Превью расходует декодирование и сеть; на слабых устройствах отключите его.', link: 'channel-preview', linkText: 'Превью каналов' },
    { icon: 'keyboard', accent: 'violet', title: 'Горячие клавиши и персонализация', tag: 'Управление', purpose: 'Горячие клавиши, языки, темы и минимальный режим для повседневной работы.', usage: 'Смотрите список клавиш в разделе горячих клавиш; язык и тема задаются в настройках, F1 экспортирует журнал.', note: 'Часть клавиш не работает при вводе текста и в полноэкранных панелях; при сбоях проверьте журнал и FAQ.', link: 'keyboard-shortcuts', linkText: 'Горячие клавиши' },
  ],
  resourcesTitle: 'Дополнительные материалы',
  resources: [
    { icon: 'book', title: 'Возможности', description: 'Полный список функций', href: 'features' },
    { icon: 'sliders', title: 'Настройки', description: 'Все параметры', href: 'configuration' },
    { icon: 'help', title: 'FAQ', description: 'Частые проблемы и решения', href: 'faq' },
    { icon: 'map', title: 'Дорожная карта', description: 'Планы и прогресс', href: 'roadmap' },
    { icon: 'code', title: 'Архитектура', description: 'Структура и стек', href: 'architecture' },
    { icon: 'terminal', title: 'Разработка', description: 'Сборка и запуск', href: 'development' },
  ],
  noticeTitle: 'Перед началом',
  notice: 'SrcBox не предоставляет и не размещает плейлисты или медиаконтент. Все источники вы настраиваете сами и отвечаете за их легальность.',
}

const copies: Record<HomeLocale, GuideCopy> = { zh, en, 'zh-TW': zhTw, ru }

export function getGuideCopy(locale?: string): GuideCopy {
  return copies[(locale || 'zh') as HomeLocale] || zh
}
