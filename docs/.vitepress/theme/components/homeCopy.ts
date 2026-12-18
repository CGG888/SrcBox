export type HomeLocale = 'zh' | 'zh-TW' | 'en' | 'ru'

export interface IconText {
  icon: string
  text: string
}

export interface DemoItem {
  id: 'fcc' | 'catchup' | 'timeshift'
  tab: string
  title: string
  description: string
  bullets: string[]
  src: string
  poster: string
  alt: string
  guide: 'features' | 'catchup'
}

export interface FeatureItem {
  icon: string
  accent: 'mint' | 'sky' | 'rose' | 'violet' | 'aqua' | 'amber'
  title: string
  description: string
  tags: string[]
}

export interface GalleryItem {
  id: string
  title: string
  description: string
  src: string
  alt: string
}

export interface HomeCopy {
  hero: {
    eyebrow: string
    titleA: string
    titleB: string
    tagline: string[]
    primary: string
    secondary: string
    meta: string[]
    caption: string
    floatTitle: string
    floatSub: string
    stripLabel: string
    strip: IconText[]
  }
  demo: {
    eyebrow: string
    title: string
    lead: string
    playLabel: string
    mutedLabel: string
    detailLink: string
    items: DemoItem[]
  }
  features: {
    eyebrow: string
    title: string
    lead: string
    linkLabel: string
    items: FeatureItem[]
  }
  gallery: {
    eyebrow: string
    title: string
    lead: string
    expandLabel: string
    closeLabel: string
    prevLabel: string
    nextLabel: string
    items: GalleryItem[]
  }
  tech: {
    eyebrow: string
    title: string
    lead: string
    introTitle: string
    introText: string
    boardLabel: string
    stack: { name: string; role: string }[]
    architecture: { index: string; name: string; items: string[] }[]
  }
  start: {
    eyebrow: string
    title: string
    lead: string
    steps: { icon: string; label: string; title: string; description: string; linkText: string; href: string }[]
    resourcesTitle: string
    resources: { icon: string; title: string; description: string; href: string; external?: boolean }[]
    cta: {
      eyebrow: string
      title: string
      lead: string
      primary: string
      secondary: string
      note: string
    }
  }
}

export const LINKS = {
  latestRelease: 'https://github.com/CGG888/SrcBox/releases/latest',
  releaseNotes: 'https://github.com/CGG888/SrcBox/releases/tag/v1.1.25',
  repository: 'https://github.com/CGG888/SrcBox',
  issues: 'https://github.com/CGG888/SrcBox/issues',
}

export function guideHref(locale: HomeLocale, page = ''): string {
  const prefix = locale === 'zh' ? '' : `/${locale}`
  return `${prefix}/guide/${page}`
}

const videos = {
  fcc: { src: '/screenshots/fast-zapping.mp4', poster: '/screenshots/demo-fcc.jpg' },
  catchup: { src: '/screenshots/catchup.mp4', poster: '/screenshots/demo-catchup.jpg' },
  timeshift: { src: '/screenshots/timeshift.mp4', poster: '/screenshots/demo-timeshift.jpg' },
}

const zh: HomeCopy = {
  hero: {
    eyebrow: 'v1.1.25 正式发布',
    titleA: '每一秒精彩，',
    titleB: '都不必等待。',
    tagline: [
      '基于 libmpv 内核的高性能 Windows IPTV 播放器。',
      '从直播、时移到多屏观看，好内容始终快人一步。',
    ],
    primary: '下载 Windows 版',
    secondary: '查看使用指南',
    meta: ['Windows 10 / 11 (x64)', '免费开源 · MIT 许可'],
    caption: '一个源匣，直播、回看、多屏都在这里。',
    floatTitle: 'FCC 极速切台',
    floatSub: '毫秒级响应，好戏不等人',
    stripLabel: '为每一种观看方式而来',
    strip: [
      { icon: 'zap', text: '毫秒级切台' },
      { icon: 'calendar', text: 'EPG 电子节目单' },
      { icon: 'history', text: '时移与回看' },
      { icon: 'grid', text: '多屏同看' },
    ],
  },
  demo: {
    eyebrow: '实机演示',
    title: '切台、回看、时移，一气呵成。',
    lead: '不是一张静态的功能表，而是源匣运行时的真实记录。选一个场景，看看流畅观看本来的样子。',
    playLabel: '播放实机演示',
    mutedLabel: '实机录制 · 静音演示',
    detailLink: '查看相关指南',
    items: [
      {
        id: 'fcc',
        tab: '极速切台',
        title: '想看的频道，不必等。',
        description: '毫秒级快速切台，告别传统 IPTV 的漫长等待。按下按键，下一路精彩随即开场。',
        bullets: ['毫秒级快速切台', '告别缓冲与漫长等待'],
        ...videos.fcc,
        alt: '源匣 FCC 极速切台实机演示',
        guide: 'features',
      },
      {
        id: 'catchup',
        tab: '节目回看',
        title: '错过的节目，随时补回来。',
        description: '基于模板自动生成回看地址，精彩节目不再受播出时间束缚。顺着节目单点下去，错过的片段就能重新播放。',
        bullets: ['模板生成回看地址', '精彩节目，错过后也能重温'],
        ...videos.catchup,
        alt: '源匣 Catchup 节目回放实机演示',
        guide: 'catchup',
      },
      {
        id: 'timeshift',
        tab: '直播时移',
        title: '正在直播，也能往回看。',
        description: '拖动进度条，回到刚刚错过的画面。直播时间线由你掌控，精彩不必卡在准时。',
        bullets: ['实时拖动直播进度条', '随时回看直播历史'],
        ...videos.timeshift,
        alt: '源匣 Timeshift 直播时移实机演示',
        guide: 'catchup',
      },
    ],
  },
  features: {
    eyebrow: '不止于播放',
    title: '把直播的每个细节，都做得顺手。',
    lead: '从找台、看节目到录制与远程控制，源匣把日常观看最常用的能力，放在触手可及的位置。',
    linkLabel: '查看完整功能说明',
    items: [
      {
        icon: 'channels',
        accent: 'mint',
        title: 'M3U + EPG，频道井井有条',
        description: '支持本地与远程 M3U 播放列表，完整 XMLTV 电子节目单按源渐进加载；分组、搜索、收藏与历史，让找台更顺手。',
        tags: ['M3U', 'XMLTV', '频道管理'],
      },
      {
        icon: 'camera',
        accent: 'sky',
        title: '换台之前，先看一眼',
        description: '鼠标悬停频道即可显示频道快照预览，不必盲选。需要 rtp2httpd 支持 X-Request-Snapshot。',
        tags: ['悬停预览', 'X-Request-Snapshot'],
      },
      {
        icon: 'record',
        accent: 'rose',
        title: '预约录制，精彩不错过',
        description: '前台、后台双模式录制，到点自动开录；支持 WebDAV 云端同步与恢复，把喜欢的节目留到自己有空的时候。',
        tags: ['前台 / 后台', 'WebDAV 同步'],
      },
      {
        icon: 'grid',
        accent: 'violet',
        title: '多屏同看，一屏尽览',
        description: '支持 4 / 6 / 9 个画面同时播放，数字键快速切换。新闻、球赛与喜欢的节目，不必再来回换台。',
        tags: ['4 / 6 / 9 屏', '数字键切换'],
      },
      {
        icon: 'smartphone',
        accent: 'aqua',
        title: 'Web 远程控制，手机就是遥控器',
        description: '浏览器直接操控播放器，标准遥控盘与完整界面随需切换。同一端口支持 HTTPS，还可安装到手机主屏幕。',
        tags: ['浏览器操控', 'HTTPS', '手机主屏幕'],
      },
      {
        icon: 'cpu',
        accent: 'amber',
        title: '硬件解码，流畅也更从容',
        description: '按运行环境自动切换 D3D11VA、DXVA2、NVDEC 与软件解码，让合适的硬件承担解码工作。',
        tags: ['D3D11VA', 'DXVA2', 'NVDEC'],
      },
    ],
  },
  gallery: {
    eyebrow: '界面巡礼',
    title: '熟悉的操作，也可以赏心悦目。',
    lead: '从节目单到多窗口，每一处界面都为观看而设计。点击任意截图，放大查看细节。',
    expandLabel: '放大查看',
    closeLabel: '关闭预览',
    prevLabel: '上一张',
    nextLabel: '下一张',
    items: [
      {
        id: 'epg',
        title: 'EPG 电子节目单',
        description: '节目安排一目了然，回看与预约都在手边。',
        src: '/screenshots/epg.png',
        alt: '源匣 EPG 电子节目单界面：左侧为节目时间表，中央正在播放电视画面。',
      },
      {
        id: 'multiscreen',
        title: '多屏播放',
        description: '多路画面同屏呈现，快速切换想关注的那一路。',
        src: '/screenshots/multiscreen.png',
        alt: '源匣多屏播放界面：六个电视频道画面同时排列在窗口中。',
      },
      {
        id: 'settings',
        title: '设置中心',
        description: '语言、外观与播放选项，井井有条地集中管理。',
        src: '/screenshots/settings.png',
        alt: '源匣设置中心界面：在正在播放的频道上方打开设置弹窗。',
      },
      {
        id: 'videosnapshot',
        title: '频道快照预览',
        description: '悬停频道即可预览画面，换台之前心里有数。',
        src: '/screenshots/videosnapshot.png',
        alt: '源匣频道快照预览界面：频道列表上方弹出正在播放的画面快照。',
      },
    ],
  },
  tech: {
    eyebrow: '硬核内里',
    title: '流畅的底气，来自扎实的底层。',
    lead: '成熟的播放内核、现代化的桌面框架，加上清晰分层的架构，共同托起每一次稳定播放。',
    introTitle: '为桌面播放而打磨。',
    introText: '源匣把 libmpv 的播放能力带进 WPF，让直播、时移、录制与远程控制在同一套架构里协同工作。',
    boardLabel: '架构分层',
    stack: [
      { name: 'libmpv', role: '播放内核' },
      { name: 'WPF + ModernWpf', role: 'UI 框架' },
      { name: 'C# (.NET 8)', role: '开发语言' },
      { name: 'WebDAV', role: '录播同步' },
      { name: 'WebSocket + HTTP', role: '远程控制' },
      { name: 'Downloader', role: '分段下载' },
      { name: 'VitePress', role: '文档站点' },
    ],
    architecture: [
      { index: '01', name: 'Presentation', items: ['MainWindow', 'ViewModels', 'MenuBuilder'] },
      { index: '02', name: 'Application', items: ['Settings', 'PlaybackSettings'] },
      { index: '03', name: 'Platform', items: ['MpvPlayer', 'MpvPlayerEngineAdapter'] },
      { index: '04', name: 'Services', items: ['M3U/EPG', 'Recording', 'WebDAV'] },
    ],
  },
  start: {
    eyebrow: '从这里开始',
    title: '三步，开场你的直播时光。',
    lead: '从下载到开播，路径清晰简单。你只需要准备好自己合法拥有的节目源。',
    steps: [
      {
        icon: 'download',
        label: '01',
        title: '安装源匣',
        description: '下载 Windows 安装包，支持 Windows 10 / 11 (x64)，安装包已内置 .NET 8 桌面运行时。',
        linkText: '前往下载',
        href: LINKS.latestRelease,
      },
      {
        icon: 'channels',
        label: '02',
        title: '添加频道来源',
        description: '导入你自行准备的 M3U 播放列表，按需搭配 XMLTV 节目单，让频道与节目单各就各位。',
        linkText: '查看配置指南',
        href: guideHref('zh', 'configuration'),
      },
      {
        icon: 'play',
        label: '03',
        title: '开始观看',
        description: '打开喜欢的频道，尝试搜索、收藏与数字键换台，或在节目单里开启回看与预约。',
        linkText: '浏览使用指南',
        href: guideHref('zh'),
      },
    ],
    resourcesTitle: '需要更多帮助？',
    resources: [
      { icon: 'book', title: '使用指南', description: '功能说明与配置方法', href: guideHref('zh') },
      { icon: 'keyboard', title: '键盘快捷键', description: '记住几个键，操作更顺手', href: guideHref('zh', 'keyboard-shortcuts') },
      { icon: 'help', title: '常见问题', description: '遇到疑问，先来这里找答案', href: guideHref('zh', 'faq') },
      { icon: 'message', title: '问题反馈', description: '报告 Bug 或提出建议', href: LINKS.issues, external: true },
    ],
    cta: {
      eyebrow: '下一段好戏',
      title: '下一段好戏，现在开场。',
      lead: '免费开源，为 Windows 打造。把源匣装进桌面，把喜欢的频道放进每一天。',
      primary: '下载最新版本',
      secondary: '在 GitHub 查看源码',
      note: '支持 Windows 10 / 11 (x64) · 最新版本 v1.1.25',
    },
  },
}

const zhTW: HomeCopy = {
  hero: {
    eyebrow: 'v1.1.25 正式發佈',
    titleA: '每一秒精彩，',
    titleB: '都不必等待。',
    tagline: [
      '基於 libmpv 核心的高效能 Windows IPTV 播放器。',
      '從直播、時移到多屏觀看，好內容始終快人一步。',
    ],
    primary: '下載 Windows 版',
    secondary: '查看使用指南',
    meta: ['Windows 10 / 11 (x64)', '免費開源 · MIT 授權'],
    caption: '一個源匣，直播、回看、多屏都在這裡。',
    floatTitle: 'FCC 極速切台',
    floatSub: '毫秒級回應，好戲不等人',
    stripLabel: '為每一種觀看方式而來',
    strip: [
      { icon: 'zap', text: '毫秒級切台' },
      { icon: 'calendar', text: 'EPG 電子節目單' },
      { icon: 'history', text: '時移與回看' },
      { icon: 'grid', text: '多屏同看' },
    ],
  },
  demo: {
    eyebrow: '實機演示',
    title: '切台、回看、時移，一氣呵成。',
    lead: '不是一張靜態的功能表，而是源匣執行時的真實記錄。選一個場景，看看流暢觀看本來的樣子。',
    playLabel: '播放實機演示',
    mutedLabel: '實機錄製 · 靜音演示',
    detailLink: '查看相關指南',
    items: [
      {
        id: 'fcc',
        tab: '極速切台',
        title: '想看的頻道，不必等。',
        description: '毫秒級快速切台，告別傳統 IPTV 的漫長等待。按下按鍵，下一路精彩隨即開場。',
        bullets: ['毫秒級快速切台', '告別緩衝與漫長等待'],
        ...videos.fcc,
        alt: '源匣 FCC 極速切台實機演示',
        guide: 'features',
      },
      {
        id: 'catchup',
        tab: '節目回看',
        title: '錯過的節目，隨時補回來。',
        description: '基於模板自動產生回看位址，精彩節目不再受播出時間束縛。順著節目單點下去，錯過的片段就能重新播放。',
        bullets: ['模板產生回看位址', '精彩節目，錯過後也能重溫'],
        ...videos.catchup,
        alt: '源匣 Catchup 節目回放實機演示',
        guide: 'catchup',
      },
      {
        id: 'timeshift',
        tab: '直播時移',
        title: '正在直播，也能往回看。',
        description: '拖動進度條，回到剛剛錯過的畫面。直播時間線由你掌控，精彩不必卡在準時。',
        bullets: ['即時拖動直播進度條', '隨時回看直播歷史'],
        ...videos.timeshift,
        alt: '源匣 Timeshift 直播時移實機演示',
        guide: 'catchup',
      },
    ],
  },
  features: {
    eyebrow: '不止於播放',
    title: '把直播的每個細節，都做得順手。',
    lead: '從找台、看節目到錄製與遠端控制，源匣把日常觀看最常用的能力，放在觸手可及的位置。',
    linkLabel: '查看完整功能說明',
    items: [
      {
        icon: 'channels',
        accent: 'mint',
        title: 'M3U + EPG，頻道井井有條',
        description: '支援本地與遠端 M3U 播放清單，完整 XMLTV 電子節目單按來源漸進載入；分組、搜尋、收藏與歷史，讓找台更順手。',
        tags: ['M3U', 'XMLTV', '頻道管理'],
      },
      {
        icon: 'camera',
        accent: 'sky',
        title: '換台之前，先看一眼',
        description: '滑鼠懸停頻道即可顯示頻道快照預覽，不必盲選。需要 rtp2httpd 支援 X-Request-Snapshot。',
        tags: ['懸停預覽', 'X-Request-Snapshot'],
      },
      {
        icon: 'record',
        accent: 'rose',
        title: '預約錄製，精彩不錯過',
        description: '前台、後台雙模式錄製，到點自動開錄；支援 WebDAV 雲端同步與還原，把喜歡的節目留到自己有空的時候。',
        tags: ['前台 / 後台', 'WebDAV 同步'],
      },
      {
        icon: 'grid',
        accent: 'violet',
        title: '多屏同看，一屏盡覽',
        description: '支援 4 / 6 / 9 個畫面同時播放，數字鍵快速切換。新聞、球賽與喜歡的節目，不必再來回換台。',
        tags: ['4 / 6 / 9 屏', '數字鍵切換'],
      },
      {
        icon: 'smartphone',
        accent: 'aqua',
        title: 'Web 遠端控制，手機就是遙控器',
        description: '瀏覽器直接操控播放器，標準遙控盤與完整介面隨需切換。同一埠號支援 HTTPS，還可安裝到手機主畫面。',
        tags: ['瀏覽器操控', 'HTTPS', '手機主畫面'],
      },
      {
        icon: 'cpu',
        accent: 'amber',
        title: '硬體解碼，流暢也更從容',
        description: '按執行環境自動切換 D3D11VA、DXVA2、NVDEC 與軟體解碼，讓合適的硬體承擔解碼工作。',
        tags: ['D3D11VA', 'DXVA2', 'NVDEC'],
      },
    ],
  },
  gallery: {
    eyebrow: '介面巡禮',
    title: '熟悉的操作，也可以賞心悅目。',
    lead: '從節目單到多視窗，每一處介面都為觀看而設計。點擊任意截圖，放大查看細節。',
    expandLabel: '放大查看',
    closeLabel: '關閉預覽',
    prevLabel: '上一張',
    nextLabel: '下一張',
    items: [
      {
        id: 'epg',
        title: 'EPG 電子節目單',
        description: '節目安排一目了然，回看與預約都在手邊。',
        src: '/screenshots/epg.png',
        alt: '源匣 EPG 電子節目單介面：左側為節目時間表，中央正在播放電視畫面。',
      },
      {
        id: 'multiscreen',
        title: '多屏播放',
        description: '多路畫面同屏呈現，快速切換想關注的那一路。',
        src: '/screenshots/multiscreen.png',
        alt: '源匣多屏播放介面：六個電視頻道畫面同時排列在視窗中。',
      },
      {
        id: 'settings',
        title: '設定中心',
        description: '語言、外觀與播放選項，井井有條地集中管理。',
        src: '/screenshots/settings.png',
        alt: '源匣設定中心介面：在正在播放的頻道上方開啟設定視窗。',
      },
      {
        id: 'videosnapshot',
        title: '頻道快照預覽',
        description: '懸停頻道即可預覽畫面，換台之前心裡有數。',
        src: '/screenshots/videosnapshot.png',
        alt: '源匣頻道快照預覽介面：頻道清單上方彈出正在播放的畫面快照。',
      },
    ],
  },
  tech: {
    eyebrow: '硬核內裡',
    title: '流暢的底氣，來自紮實的底層。',
    lead: '成熟的播放核心、現代化的桌面框架，加上清晰分層的架構，共同托起每一次穩定播放。',
    introTitle: '為桌面播放而打磨。',
    introText: '源匣把 libmpv 的播放能力帶進 WPF，讓直播、時移、錄製與遠端控制在同一套架構裡協同工作。',
    boardLabel: '架構分層',
    stack: [
      { name: 'libmpv', role: '播放核心' },
      { name: 'WPF + ModernWpf', role: 'UI 框架' },
      { name: 'C# (.NET 8)', role: '開發語言' },
      { name: 'WebDAV', role: '錄播同步' },
      { name: 'WebSocket + HTTP', role: '遠端控制' },
      { name: 'Downloader', role: '分段下載' },
      { name: 'VitePress', role: '文件站點' },
    ],
    architecture: [
      { index: '01', name: 'Presentation', items: ['MainWindow', 'ViewModels', 'MenuBuilder'] },
      { index: '02', name: 'Application', items: ['Settings', 'PlaybackSettings'] },
      { index: '03', name: 'Platform', items: ['MpvPlayer', 'MpvPlayerEngineAdapter'] },
      { index: '04', name: 'Services', items: ['M3U/EPG', 'Recording', 'WebDAV'] },
    ],
  },
  start: {
    eyebrow: '從這裡開始',
    title: '三步，開場你的直播時光。',
    lead: '從下載到開播，路徑清晰簡單。你只需要準備好自己合法擁有的節目來源。',
    steps: [
      {
        icon: 'download',
        label: '01',
        title: '安裝源匣',
        description: '下載 Windows 安裝包，支援 Windows 10 / 11 (x64)，安裝包已內建 .NET 8 桌面執行階段。',
        linkText: '前往下載',
        href: LINKS.latestRelease,
      },
      {
        icon: 'channels',
        label: '02',
        title: '加入頻道來源',
        description: '匯入你自行準備的 M3U 播放清單，按需搭配 XMLTV 節目單，讓頻道與節目單各就各位。',
        linkText: '查看設定指南',
        href: '/zh-TW/guide/configuration',
      },
      {
        icon: 'play',
        label: '03',
        title: '開始觀看',
        description: '開啟喜歡的頻道，嘗試搜尋、收藏與數字鍵換台，或在節目單裡開啟回看與預約。',
        linkText: '瀏覽使用指南',
        href: '/zh-TW/guide/',
      },
    ],
    resourcesTitle: '需要更多協助？',
    resources: [
      { icon: 'book', title: '使用指南', description: '功能說明與設定方法', href: '/zh-TW/guide/' },
      { icon: 'keyboard', title: '鍵盤快捷鍵', description: '記住幾個鍵，操作更順手', href: '/zh-TW/guide/keyboard-shortcuts' },
      { icon: 'help', title: '常見問題', description: '遇到疑問，先在這裡找答案', href: '/zh-TW/guide/faq' },
      { icon: 'message', title: '問題回報', description: '回報 Bug 或提出建議', href: LINKS.issues, external: true },
    ],
    cta: {
      eyebrow: '下一段好戲',
      title: '下一段好戲，現在開場。',
      lead: '免費開源，為 Windows 打造。把源匣裝進桌面，把喜歡的頻道放進每一天。',
      primary: '下載最新版本',
      secondary: '在 GitHub 查看原始碼',
      note: '支援 Windows 10 / 11 (x64) · 最新版本 v1.1.25',
    },
  },
}

const en: HomeCopy = {
  hero: {
    eyebrow: 'v1.1.25 is now available',
    titleA: 'Every moment,',
    titleB: 'without the wait.',
    tagline: [
      'A high-performance Windows IPTV player powered by libmpv.',
      'Live TV, catch-up and multi-screen viewing — all a beat faster.',
    ],
    primary: 'Download for Windows',
    secondary: 'Explore the guide',
    meta: ['Windows 10 / 11 (x64)', 'Free & open source · MIT'],
    caption: 'One window. Your whole viewing world.',
    floatTitle: 'FCC Fast Zapping',
    floatSub: 'Millisecond response. No waiting.',
    stripLabel: 'Made for the way you watch',
    strip: [
      { icon: 'zap', text: 'Instant channel switching' },
      { icon: 'calendar', text: 'XMLTV EPG guide' },
      { icon: 'history', text: 'Timeshift & catch-up' },
      { icon: 'grid', text: 'Multi-screen viewing' },
    ],
  },
  demo: {
    eyebrow: 'See it in action',
    title: 'Switch, replay, rewind. All in stride.',
    lead: 'Not a list of promises — real recordings of SrcBox at work. Pick a moment and see how fluid viewing feels.',
    playLabel: 'Play live demo',
    mutedLabel: 'Recorded in-app · muted demo',
    detailLink: 'Read the related guide',
    items: [
      {
        id: 'fcc',
        tab: 'Fast zapping',
        title: 'Your next channel, without the wait.',
        description: 'Millisecond-level channel switching leaves buffering behind. Press a key and the next show starts right away.',
        bullets: ['Millisecond-level channel switching', 'Say goodbye to long buffering waits'],
        ...videos.fcc,
        alt: 'SrcBox FCC fast channel switching demo',
        guide: 'features',
      },
      {
        id: 'catchup',
        tab: 'Catch-up',
        title: 'Missed a show? Go back and watch.',
        description: 'Catch-up links are generated automatically from your templates, so a programme you missed is never out of reach. Pick it from the guide and press play.',
        bullets: ['Catch-up links generated from templates', 'Replay favourite programmes whenever you like'],
        ...videos.catchup,
        alt: 'SrcBox catch-up programme replay demo',
        guide: 'catchup',
      },
      {
        id: 'timeshift',
        tab: 'Timeshift',
        title: 'Live TV, with a rewind button.',
        description: 'Drag along the progress bar to revisit what just happened. With timeshift, the live timeline moves at your pace.',
        bullets: ['Drag the live progress bar in real time', 'Rewind live history whenever you need'],
        ...videos.timeshift,
        alt: 'SrcBox live timeshift demo',
        guide: 'catchup',
      },
    ],
  },
  features: {
    eyebrow: 'Beyond playback',
    title: 'Every detail of live TV, made effortless.',
    lead: 'From finding a channel to recording it or controlling playback from your phone, SrcBox keeps everyday features close at hand.',
    linkLabel: 'Explore all features',
    items: [
      {
        icon: 'channels',
        accent: 'mint',
        title: 'M3U + EPG, neatly in tune',
        description: 'Bring local and remote M3U playlists together with full XMLTV guides, loaded progressively per source. Groups, search, favourites and history keep every channel within easy reach.',
        tags: ['M3U', 'XMLTV', 'Channel management'],
      },
      {
        icon: 'camera',
        accent: 'sky',
        title: 'See it before you switch',
        description: 'Hover over a channel to preview a snapshot, so you never pick blind. Requires rtp2httpd support for X-Request-Snapshot.',
        tags: ['Hover preview', 'X-Request-Snapshot'],
      },
      {
        icon: 'record',
        accent: 'rose',
        title: 'Scheduled recording, nothing missed',
        description: 'Record in foreground or background mode, starting automatically on schedule. Sync and restore with WebDAV and save favourite shows for when you have time.',
        tags: ['Foreground / background', 'WebDAV sync'],
      },
      {
        icon: 'grid',
        accent: 'violet',
        title: 'More on screen, more to enjoy',
        description: 'Watch 4, 6 or 9 streams at the same time and move between them with the number keys. News, sport and favourites — no more back-and-forth zapping.',
        tags: ['4 / 6 / 9 views', 'Number-key switching'],
      },
      {
        icon: 'smartphone',
        accent: 'aqua',
        title: 'Web Remote: your phone is the remote',
        description: 'Control the player straight from a browser, switching between a standard remote pad and the full interface. HTTPS runs on the same port, and the web app can be added to your phone\'s home screen.',
        tags: ['Browser control', 'HTTPS', 'Home screen'],
      },
      {
        icon: 'cpu',
        accent: 'amber',
        title: 'Hardware decoding, quietly powerful',
        description: 'Automatically switches between D3D11VA, DXVA2, NVDEC and software decoding, putting the right hardware to work.',
        tags: ['D3D11VA', 'DXVA2', 'NVDEC'],
      },
    ],
  },
  gallery: {
    eyebrow: 'A closer look',
    title: 'Familiar controls, beautifully considered.',
    lead: 'From the programme guide to multi-view playback, every screen is shaped around watching. Click any screenshot to see the details up close.',
    expandLabel: 'Enlarge screenshot',
    closeLabel: 'Close preview',
    prevLabel: 'Previous screenshot',
    nextLabel: 'Next screenshot',
    items: [
      {
        id: 'epg',
        title: 'EPG programme guide',
        description: 'Schedules at a glance, with catch-up and reminders close at hand.',
        src: '/screenshots/epg.png',
        alt: 'SrcBox EPG guide with a programme schedule on the left and live TV in the centre.',
      },
      {
        id: 'multiscreen',
        title: 'Multi-screen playback',
        description: 'Several channels side by side, with quick focus switching.',
        src: '/screenshots/multiscreen.png',
        alt: 'SrcBox multi-screen view showing six TV channels at once.',
      },
      {
        id: 'settings',
        title: 'Settings centre',
        description: 'Language, appearance and playback options, neatly in one place.',
        src: '/screenshots/settings.png',
        alt: 'SrcBox settings window opened over a playing channel.',
      },
      {
        id: 'videosnapshot',
        title: 'Channel snapshot preview',
        description: 'Hover a channel to preview the picture before you switch.',
        src: '/screenshots/videosnapshot.png',
        alt: 'SrcBox channel snapshot preview appearing above the channel list.',
      },
    ],
  },
  tech: {
    eyebrow: 'Under the hood',
    title: 'Smooth playback starts with a solid foundation.',
    lead: 'A proven playback engine, a modern desktop framework and a clean layered architecture work together behind every stable stream.',
    introTitle: 'Engineered for desktop playback.',
    introText: 'SrcBox brings libmpv playback into WPF, so live TV, timeshift, recording and remote control work together in one architecture.',
    boardLabel: 'Architecture layers',
    stack: [
      { name: 'libmpv', role: 'Playback engine' },
      { name: 'WPF + ModernWpf', role: 'UI framework' },
      { name: 'C# (.NET 8)', role: 'Language' },
      { name: 'WebDAV', role: 'Recording sync' },
      { name: 'WebSocket + HTTP', role: 'Remote control' },
      { name: 'Downloader', role: 'Segment download' },
      { name: 'VitePress', role: 'Documentation' },
    ],
    architecture: [
      { index: '01', name: 'Presentation', items: ['MainWindow', 'ViewModels', 'MenuBuilder'] },
      { index: '02', name: 'Application', items: ['Settings', 'PlaybackSettings'] },
      { index: '03', name: 'Platform', items: ['MpvPlayer', 'MpvPlayerEngineAdapter'] },
      { index: '04', name: 'Services', items: ['M3U/EPG', 'Recording', 'WebDAV'] },
    ],
  },
  start: {
    eyebrow: 'Start here',
    title: 'Three steps to your first channel.',
    lead: 'From download to playback, the path is clear and simple. All you need is a lawful programme source of your own.',
    steps: [
      {
        icon: 'download',
        label: '01',
        title: 'Install SrcBox',
        description: 'Download the Windows installer for Windows 10 / 11 (x64). The .NET 8 Desktop Runtime is already bundled.',
        linkText: 'Get the download',
        href: LINKS.latestRelease,
      },
      {
        icon: 'channels',
        label: '02',
        title: 'Add your channels',
        description: 'Import an M3U playlist you prepared yourself, add an XMLTV guide if you like, and let every channel fall into place.',
        linkText: 'Read the configuration guide',
        href: guideHref('en', 'configuration'),
      },
      {
        icon: 'play',
        label: '03',
        title: 'Start watching',
        description: 'Open a favourite channel and try search, favourites or number-key switching. Then explore catch-up and reminders in the guide.',
        linkText: 'Browse the user guide',
        href: guideHref('en'),
      },
    ],
    resourcesTitle: 'Need a hand?',
    resources: [
      { icon: 'book', title: 'User guide', description: 'Features and configuration', href: guideHref('en') },
      { icon: 'keyboard', title: 'Keyboard shortcuts', description: 'A few keys that go a long way', href: guideHref('en', 'keyboard-shortcuts') },
      { icon: 'help', title: 'FAQ', description: 'Answers to common questions', href: guideHref('en', 'faq') },
      { icon: 'message', title: 'Report an issue', description: 'Share a bug or an idea', href: LINKS.issues, external: true },
    ],
    cta: {
      eyebrow: 'Your next great watch',
      title: 'Your next show starts now.',
      lead: 'Free, open source and built for Windows. Put SrcBox on your desktop and your favourite channels into every day.',
      primary: 'Download the latest version',
      secondary: 'View the source on GitHub',
      note: 'For Windows 10 / 11 (x64) · Latest version v1.1.25',
    },
  },
}

const ru: HomeCopy = {
  hero: {
    eyebrow: 'Доступна версия v1.1.25',
    titleA: 'Любимые каналы —',
    titleB: 'без ожидания.',
    tagline: [
      'Быстрый IPTV-плеер для Windows на базе libmpv.',
      'Прямой эфир, архив и мультиэкран — всё на шаг быстрее.',
    ],
    primary: 'Скачать для Windows',
    secondary: 'Открыть руководство',
    meta: ['Windows 10 / 11 (x64)', 'Бесплатно · открытый код · MIT'],
    caption: 'Одно окно — весь ваш эфир.',
    floatTitle: 'FCC: мгновенный эфир',
    floatSub: 'Переключение за миллисекунды',
    stripLabel: 'Для привычного вам просмотра',
    strip: [
      { icon: 'zap', text: 'Мгновенное переключение' },
      { icon: 'calendar', text: 'Программа XMLTV' },
      { icon: 'history', text: 'Архив и Timeshift' },
      { icon: 'grid', text: 'Мультиэкран' },
    ],
  },
  demo: {
    eyebrow: 'Живая демонстрация',
    title: 'Переключение, архив, перемотка — всё легко.',
    lead: 'Не список обещаний, а реальные записи работы SrcBox. Выберите сценарий и посмотрите, как выглядит по-настоящему плавный просмотр.',
    playLabel: 'Смотреть демонстрацию',
    mutedLabel: 'Запись из приложения · без звука',
    detailLink: 'Открыть руководство',
    items: [
      {
        id: 'fcc',
        tab: 'Переключение',
        title: 'Следующий канал — без ожидания.',
        description: 'Переключение за миллисекунды оставляет буферизацию позади. Нажали клавишу — и следующая передача уже на экране.',
        bullets: ['Переключение каналов за миллисекунды', 'Без долгого ожидания и буферизации'],
        ...videos.fcc,
        alt: 'Демонстрация быстрого переключения каналов FCC в SrcBox',
        guide: 'features',
      },
      {
        id: 'catchup',
        tab: 'Архив передач',
        title: 'Пропустили передачу? Вернитесь к ней.',
        description: 'Ссылки на архив создаются автоматически по вашим шаблонам, поэтому пропущенная программа не потеряется. Найдите её в телегиде и нажмите воспроизведение.',
        bullets: ['Архив по шаблонам вашего источника', 'Любимые передачи можно пересматривать когда угодно'],
        ...videos.catchup,
        alt: 'Демонстрация просмотра архивных программ в SrcBox',
        guide: 'catchup',
      },
      {
        id: 'timeshift',
        tab: 'Timeshift',
        title: 'Прямой эфир с кнопкой перемотки.',
        description: 'Перетащите ползунок по шкале эфира, чтобы вернуться к только что пропущенному моменту. Смотрите в удобном вам темпе.',
        bullets: ['Перемотка прямого эфира в реальном времени', 'Возврат к моментам, которые только что прошли'],
        ...videos.timeshift,
        alt: 'Демонстрация перемотки прямого эфира Timeshift в SrcBox',
        guide: 'catchup',
      },
    ],
  },
  features: {
    eyebrow: 'Больше, чем воспроизведение',
    title: 'Каждая деталь эфира — под вашим контролем.',
    lead: 'От поиска канала до записи и управления со смартфона: SrcBox держит повседневные функции под рукой.',
    linkLabel: 'Все возможности',
    items: [
      {
        icon: 'channels',
        accent: 'mint',
        title: 'M3U + EPG: порядок в каждом канале',
        description: 'Локальные и удалённые плейлисты M3U вместе с полной программой XMLTV, которая загружается по источникам. Группы, поиск, избранное и история — нужный канал всегда рядом.',
        tags: ['M3U', 'XMLTV', 'Управление каналами'],
      },
      {
        icon: 'camera',
        accent: 'sky',
        title: 'Сначала посмотрите — потом переключитесь',
        description: 'Наведите курсор на канал, чтобы увидеть снимок кадра и не выбирать вслепую. Требуется поддержка X-Request-Snapshot в rtp2httpd.',
        tags: ['Превью при наведении', 'X-Request-Snapshot'],
      },
      {
        icon: 'record',
        accent: 'rose',
        title: 'Запись по расписанию — ничего не пропустите',
        description: 'Запись в переднем или фоновом режиме начинается автоматически в назначенное время. Синхронизируйте и восстанавливайте её через WebDAV, чтобы смотреть любимые передачи тогда, когда удобно.',
        tags: ['Передний / фоновый режим', 'Синхронизация WebDAV'],
      },
      {
        icon: 'grid',
        accent: 'violet',
        title: 'Больше экранов — больше любимого',
        description: 'Смотрите 4, 6 или 9 потоков одновременно и переключайтесь между ними цифровыми клавишами. Новости, спорт и любимые передачи — без бесконечного зеппинга.',
        tags: ['4 / 6 / 9 экранов', 'Переключение цифрами'],
      },
      {
        icon: 'smartphone',
        accent: 'aqua',
        title: 'Веб-пульт: смартфон вместо пульта',
        description: 'Управляйте плеером прямо из браузера, выбирая между стандартным пультом и полным интерфейсом. HTTPS работает на том же порту, а веб-приложение можно добавить на главный экран телефона.',
        tags: ['Управление из браузера', 'HTTPS', 'Главный экран'],
      },
      {
        icon: 'cpu',
        accent: 'amber',
        title: 'Аппаратное декодирование, тихая сила',
        description: 'Автоматически переключается между D3D11VA, DXVA2, NVDEC и программным декодированием, поручая работу подходящему оборудованию.',
        tags: ['D3D11VA', 'DXVA2', 'NVDEC'],
      },
    ],
  },
  gallery: {
    eyebrow: 'Знакомство с интерфейсом',
    title: 'Привычные действия — в продуманном интерфейсе.',
    lead: 'От программы передач до мультиэкрана: каждый экран создан вокруг просмотра. Нажмите на снимок, чтобы рассмотреть детали.',
    expandLabel: 'Увеличить снимок',
    closeLabel: 'Закрыть просмотр',
    prevLabel: 'Предыдущий снимок',
    nextLabel: 'Следующий снимок',
    items: [
      {
        id: 'epg',
        title: 'Телегид EPG',
        description: 'Расписание передач как на ладони, архив и напоминания рядом.',
        src: '/screenshots/epg.png',
        alt: 'Телегид EPG в SrcBox: слева расписание передач, в центре воспроизводится телеканал.',
      },
      {
        id: 'multiscreen',
        title: 'Мультиэкранное воспроизведение',
        description: 'Несколько каналов рядом и быстрое переключение внимания.',
        src: '/screenshots/multiscreen.png',
        alt: 'Мультиэкран SrcBox с шестью телеканалами одновременно.',
      },
      {
        id: 'settings',
        title: 'Центр настроек',
        description: 'Язык, внешний вид и параметры воспроизведения — всё в одном месте.',
        src: '/screenshots/settings.png',
        alt: 'Окно настроек SrcBox поверх воспроизводимого канала.',
      },
      {
        id: 'videosnapshot',
        title: 'Превью канала по снимку',
        description: 'Наведите на канал, чтобы увидеть кадр до переключения.',
        src: '/screenshots/videosnapshot.png',
        alt: 'Превью канала в SrcBox появляется поверх списка каналов.',
      },
    ],
  },
  tech: {
    eyebrow: 'Под капотом',
    title: 'Плавный просмотр начинается с надёжного фундамента.',
    lead: 'Проверенный движок воспроизведения, современный десктопный фреймворк и ясная слоистая архитектура — всё ради стабильного эфира.',
    introTitle: 'Создано для просмотра на десктопе.',
    introText: 'SrcBox переносит возможности libmpv в WPF, объединяя эфир, Timeshift, запись и удалённое управление в одной архитектуре.',
    boardLabel: 'Слои архитектуры',
    stack: [
      { name: 'libmpv', role: 'Движок воспроизведения' },
      { name: 'WPF + ModernWpf', role: 'UI-фреймворк' },
      { name: 'C# (.NET 8)', role: 'Язык разработки' },
      { name: 'WebDAV', role: 'Синхронизация записей' },
      { name: 'WebSocket + HTTP', role: 'Удалённое управление' },
      { name: 'Downloader', role: 'Сегментная загрузка' },
      { name: 'VitePress', role: 'Документация' },
    ],
    architecture: [
      { index: '01', name: 'Presentation', items: ['MainWindow', 'ViewModels', 'MenuBuilder'] },
      { index: '02', name: 'Application', items: ['Settings', 'PlaybackSettings'] },
      { index: '03', name: 'Platform', items: ['MpvPlayer', 'MpvPlayerEngineAdapter'] },
      { index: '04', name: 'Services', items: ['M3U/EPG', 'Recording', 'WebDAV'] },
    ],
  },
  start: {
    eyebrow: 'Начните здесь',
    title: 'Три шага до первого канала.',
    lead: 'От загрузки до просмотра — понятный и короткий путь. Всё, что нужно, — собственный легальный источник программ.',
    steps: [
      {
        icon: 'download',
        label: '01',
        title: 'Установите SrcBox',
        description: 'Скачайте установщик для Windows 10 / 11 (x64). Среда выполнения .NET 8 Desktop Runtime уже включена в установщик.',
        linkText: 'Перейти к загрузке',
        href: LINKS.latestRelease,
      },
      {
        icon: 'channels',
        label: '02',
        title: 'Добавьте свои каналы',
        description: 'Импортируйте подготовленный вами плейлист M3U и при желании подключите программу XMLTV — и каждый канал займёт своё место.',
        linkText: 'Руководство по настройке',
        href: '/ru/guide/configuration',
      },
      {
        icon: 'play',
        label: '03',
        title: 'Начните смотреть',
        description: 'Откройте любимый канал, попробуйте поиск, избранное и переключение цифрами, а затем откройте архив и напоминания в телегиде.',
        linkText: 'Открыть руководство',
        href: '/ru/guide/',
      },
    ],
    resourcesTitle: 'Нужна помощь?',
    resources: [
      { icon: 'book', title: 'Руководство', description: 'Возможности и настройка', href: '/ru/guide/' },
      { icon: 'keyboard', title: 'Горячие клавиши', description: 'Несколько клавиш для удобства', href: '/ru/guide/keyboard-shortcuts' },
      { icon: 'help', title: 'Частые вопросы', description: 'Ответы на вопросы пользователей', href: '/ru/guide/faq' },
      { icon: 'message', title: 'Сообщить о проблеме', description: 'Ошибка или идея', href: LINKS.issues, external: true },
    ],
    cta: {
      eyebrow: 'Впереди — любимое',
      title: 'Следующая любимая передача начинается сейчас.',
      lead: 'Бесплатно, с открытым кодом и для Windows. Установите SrcBox — и любимые каналы всегда под рукой.',
      primary: 'Скачать последнюю версию',
      secondary: 'Исходный код на GitHub',
      note: 'Для Windows 10 / 11 (x64) · Последняя версия v1.1.25',
    },
  },
}

const copies: Record<HomeLocale, HomeCopy> = { zh, 'zh-TW': zhTW, en, ru }

export function getHomeCopy(locale?: string): HomeCopy {
  return copies[(locale || 'zh') as HomeLocale] || zh
}
