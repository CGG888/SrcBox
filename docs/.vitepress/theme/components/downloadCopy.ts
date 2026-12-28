export type DownloadLocale = 'zh' | 'zh-TW' | 'en' | 'ru'

export interface DownloadCopy {
  pageTitle: string
  pageLead: string
  latestBadge: string
  historyBadge: string
  prereleaseBadge: string
  versionLabel: string
  publishedLabel: string
  notesLabel: string
  showNotes: string
  hideNotes: string
  installerTitle: string
  installerDesc: string
  portableTitle: string
  portableDesc: string
  portableMissing: string
  download: string
  downloadInstaller: string
  downloadPortable: string
  sourceLabel: string
  changeSource: string
  sourceModalTitle: string
  sourceModalSubtitle: string
  sourceDirectName: string
  sourceDirectDesc: string
  sourceDirectTag: string
  sourceProxyDesc: string
  sourceProxyTag: string
  sourceRecommendedTag: string
  sourceCnDesc: string
  sourceListHint: string
  copyLink: string
  linkCopied: string
  sourceConfirm: string
  sourceSave: string
  sourceSaved: (label: string) => string
  cancel: string
  downloadingVia: string
  openRelease: string
  historyLink: string
  historyTitle: string
  historyLead: string
  historyListHint: string
  historyCount: (count: number) => string
  backToDownload: string
  selectVersion: string
  selectVersionHint: string
  syncLive: string
  syncCache: string
  syncFallback: string
  syncFailed: string
  syncRefreshing: string
  refresh: string
  retry: string
  lastSynced: string
  fallbackTitle: string
  cacheTitle: string
  versionsListTitle: string
  latestSectionTitle: string
  viewAllHistory: string
  noteNoPortableForOld: string
  close: string
  dataNote: string
  checksumTitle: string
  checksumHint: string
  copyChecksum: string
  copied: string
  checksumMissing: string
}

const zh: DownloadCopy = {
  pageTitle: '下载 SrcBox',
  pageLead: '选择安装包或便携包，默认提供最新正式版本，也可切换到任意历史版本。',
  latestBadge: '最新版本',
  historyBadge: '历史版本',
  prereleaseBadge: '预发布',
  versionLabel: '版本号',
  publishedLabel: '发布时间',
  notesLabel: '更新说明',
  showNotes: '展开更新说明',
  hideNotes: '收起更新说明',
  installerTitle: 'Windows 安装包',
  installerDesc: '推荐使用，内置 .NET 8 桌面运行时，安装后即可运行。',
  portableTitle: '便携包（ZIP）',
  portableDesc: '解压即用，需要系统已安装 .NET 8 Desktop Runtime。',
  portableMissing: '该版本未提供便携包。',
  download: '下载',
  downloadInstaller: '下载安装包',
  downloadPortable: '下载便携包',
  sourceLabel: '下载源',
  changeSource: '更换下载源',
  sourceModalTitle: '选择下载源',
  sourceModalSubtitle: '请选择本次下载使用的下载源，选择结果会被记住，可在下载页随时更换。',
  sourceDirectName: 'GitHub 直连',
  sourceDirectDesc: '直接从 github.com 下载，不经过任何加速节点；GitHub 可正常访问时最可靠。',
  sourceDirectTag: '直连',
  sourceProxyDesc: 'GitHub 下载加速节点，支持安装包与便携包，完整 GitHub 链接直接拼接在地址后。',
  sourceProxyTag: '加速',
  sourceRecommendedTag: '推荐',
  sourceCnDesc: '将完整 GitHub 链接拼接为 https://gh.gh-proxy.cn/github/<GitHub 链接> 后下载。',
  sourceListHint: '可点击切换下载源；点击“复制链接”可复制当前源下的完整下载地址。',
  copyLink: '复制链接',
  linkCopied: '已复制',
  sourceConfirm: '确认并下载',
  sourceSave: '保存选择',
  sourceSaved: (label) => `已选择下载源：${label}`,
  cancel: '取消',
  downloadingVia: '正在通过',
  openRelease: '查看 GitHub Release',
  historyLink: '历史版本下载',
  historyTitle: '历史版本下载',
  historyLead: '按版本号从新到旧完整列出所有已发布的 SrcBox 版本，可下载任意历史版本。',
  historyListHint: '按版本号从新到旧排列，点击对应按钮即可通过所选下载源下载该版本。',
  historyCount: (count) => `共 ${count} 个已发布版本`,
  backToDownload: '返回最新版本下载',
  selectVersion: '选择版本',
  selectVersionHint: '默认选中最新版本，可切换到历史版本后下载。',
  syncLive: '版本数据已从 GitHub Releases 实时同步',
  syncCache: '当前显示的是本地缓存的版本数据，正在后台刷新',
  syncFallback: '当前显示的是构建时内置的版本数据，未能连接 GitHub Releases',
  syncFailed: '版本数据同步失败，已使用兜底数据展示',
  syncRefreshing: '正在同步版本数据…',
  refresh: '刷新',
  retry: '重试',
  lastSynced: '最近同步',
  fallbackTitle: '已切换到兜底版本数据',
  cacheTitle: '正在使用本地缓存',
  versionsListTitle: '全部已发布版本',
  latestSectionTitle: '最新正式版本',
  viewAllHistory: '查看全部历史版本',
  noteNoPortableForOld: '早期版本仅提供安装包',
  close: '关闭',
  dataNote: '自动同步字段：版本号、发布时间、下载链接与文件大小、SHA-256 校验值、更新说明、预发布标记。触发时机：页面加载、切回前台、每 10 分钟及手动刷新；加载失败时依次回退到本地缓存与构建时内置快照。',
  checksumTitle: '文件校验（SHA-256）',
  checksumHint: '下载完成后请核对文件 SHA-256，确保与所选版本一致。Windows 可运行 certutil -hashfile <文件名> SHA256，或在终端执行 Get-FileHash <文件名> -Algorithm SHA256。',
  copyChecksum: '复制校验值',
  copied: '已复制',
  checksumMissing: '该版本未提供 SHA-256 校验值。',
}

const zhTW: DownloadCopy = {
  pageTitle: '下載 SrcBox',
  pageLead: '選擇安裝包或可攜包，預設提供最新正式版本，也可切換到任意歷史版本。',
  latestBadge: '最新版本',
  historyBadge: '歷史版本',
  prereleaseBadge: '預發布',
  versionLabel: '版本號',
  publishedLabel: '發布時間',
  notesLabel: '更新說明',
  showNotes: '展開更新說明',
  hideNotes: '收起更新說明',
  installerTitle: 'Windows 安裝包',
  installerDesc: '推薦使用，內建 .NET 8 桌面執行階段，安裝後即可執行。',
  portableTitle: '可攜包（ZIP）',
  portableDesc: '解壓即用，需要系統已安裝 .NET 8 Desktop Runtime。',
  portableMissing: '該版本未提供可攜包。',
  download: '下載',
  downloadInstaller: '下載安裝包',
  downloadPortable: '下載可攜包',
  sourceLabel: '下載源',
  changeSource: '更換下載源',
  sourceModalTitle: '選擇下載源',
  sourceModalSubtitle: '請選擇本次下載使用的下載源，選擇結果會被記住，可在下載頁隨時更換。',
  sourceDirectName: 'GitHub 直連',
  sourceDirectDesc: '直接從 github.com 下載，不經過任何加速節點；GitHub 可正常連線時最可靠。',
  sourceDirectTag: '直連',
  sourceProxyDesc: 'GitHub 下載加速節點，支援安裝包與可攜包，完整 GitHub 連結直接拼接在位址後。',
  sourceProxyTag: '加速',
  sourceRecommendedTag: '推薦',
  sourceCnDesc: '將完整 GitHub 連結拼接為 https://gh.gh-proxy.cn/github/<GitHub 連結> 後下載。',
  sourceListHint: '可點擊切換下載源；點擊「複製連結」可複製目前來源下的完整下載網址。',
  copyLink: '複製連結',
  linkCopied: '已複製',
  sourceConfirm: '確認並下載',
  sourceSave: '儲存選擇',
  sourceSaved: (label) => `已選擇下載源：${label}`,
  cancel: '取消',
  downloadingVia: '正在透過',
  openRelease: '查看 GitHub Release',
  historyLink: '歷史版本下載',
  historyTitle: '歷史版本下載',
  historyLead: '按版本號從新到舊完整列出所有已發布的 SrcBox 版本，可下載任意歷史版本。',
  historyListHint: '按版本號從新到舊排列，點擊對應按鈕即可透過所選下載源下載該版本。',
  historyCount: (count) => `共 ${count} 個已發布版本`,
  backToDownload: '返回最新版本下載',
  selectVersion: '選擇版本',
  selectVersionHint: '預設選中最新版本，可切換到歷史版本後下載。',
  syncLive: '版本資料已從 GitHub Releases 即時同步',
  syncCache: '目前顯示的是本地快取的版本資料，正在背景重新整理',
  syncFallback: '目前顯示的是建置時內建的版本資料，未能連線 GitHub Releases',
  syncFailed: '版本資料同步失敗，已使用備援資料顯示',
  syncRefreshing: '正在同步版本資料…',
  refresh: '重新整理',
  retry: '重試',
  lastSynced: '最近同步',
  fallbackTitle: '已切換到備援版本資料',
  cacheTitle: '正在使用本地快取',
  versionsListTitle: '全部已發布版本',
  latestSectionTitle: '最新正式版本',
  viewAllHistory: '查看全部歷史版本',
  noteNoPortableForOld: '早期版本僅提供安裝包',
  close: '關閉',
  dataNote: '自動同步欄位：版本號、發布時間、下載連結與檔案大小、SHA-256 校驗值、更新說明、預發布標記。觸發時機：頁面載入、切回前景、每 10 分鐘及手動重新整理；載入失敗時依次回退到本地快取與建置時內建快照。',
  checksumTitle: '檔案校驗（SHA-256）',
  checksumHint: '下載完成後請核對檔案 SHA-256，確保與所選版本一致。Windows 可執行 certutil -hashfile <檔案名稱> SHA256，或在終端執行 Get-FileHash <檔案名稱> -Algorithm SHA256。',
  copyChecksum: '複製校驗值',
  copied: '已複製',
  checksumMissing: '該版本未提供 SHA-256 校驗值。',
}

const en: DownloadCopy = {
  pageTitle: 'Download SrcBox',
  pageLead: 'Choose the installer or portable ZIP. The latest stable release is selected by default, and any historical version can be selected as well.',
  latestBadge: 'Latest',
  historyBadge: 'Older version',
  prereleaseBadge: 'Pre-release',
  versionLabel: 'Version',
  publishedLabel: 'Published',
  notesLabel: 'Release notes',
  showNotes: 'Show release notes',
  hideNotes: 'Hide release notes',
  installerTitle: 'Windows installer',
  installerDesc: 'Recommended. Bundles the .NET 8 Desktop Runtime, ready to run after installation.',
  portableTitle: 'Portable ZIP',
  portableDesc: 'Extract and run. Requires the .NET 8 Desktop Runtime on the system.',
  portableMissing: 'This version does not provide a portable ZIP.',
  download: 'Download',
  downloadInstaller: 'Download installer',
  downloadPortable: 'Download portable ZIP',
  sourceLabel: 'Download source',
  changeSource: 'Change source',
  sourceModalTitle: 'Choose a download source',
  sourceModalSubtitle: 'Pick the mirror for this download. Your choice is remembered and can be changed at any time.',
  sourceDirectName: 'GitHub direct',
  sourceDirectDesc: 'Download straight from github.com with no acceleration node; the most reliable option when GitHub is reachable.',
  sourceDirectTag: 'Direct',
  sourceProxyDesc: 'GitHub download acceleration mirror for the installer and portable ZIP; the full GitHub URL is appended to the mirror address.',
  sourceProxyTag: 'Mirror',
  sourceRecommendedTag: 'Recommended',
  sourceCnDesc: 'Prefixes the full GitHub link as https://gh.gh-proxy.cn/github/<full GitHub link>.',
  sourceListHint: 'Click to switch download source; click Copy link to copy the full download URL for the selected source.',
  copyLink: 'Copy link',
  linkCopied: 'Copied',
  sourceConfirm: 'Confirm and download',
  sourceSave: 'Save choice',
  sourceSaved: (label) => `Download source selected: ${label}`,
  cancel: 'Cancel',
  downloadingVia: 'Downloading via',
  openRelease: 'View GitHub Release',
  historyLink: 'Version history',
  historyTitle: 'Version history',
  historyLead: 'All published SrcBox releases, ordered from newest to oldest, with download links for every version.',
  historyListHint: 'Ordered from newest to oldest. Click a button to download that version through the selected source.',
  historyCount: (count) => `${count} published releases`,
  backToDownload: 'Back to latest download',
  selectVersion: 'Select version',
  selectVersionHint: 'The latest version is selected by default; switch to any older version to download it.',
  syncLive: 'Release data synced live from GitHub Releases',
  syncCache: 'Showing locally cached release data; refreshing in the background',
  syncFallback: 'Showing the built-in release snapshot; GitHub Releases is unreachable',
  syncFailed: 'Release sync failed; showing fallback data',
  syncRefreshing: 'Syncing release data…',
  refresh: 'Refresh',
  retry: 'Retry',
  lastSynced: 'Last synced',
  fallbackTitle: 'Fallback release data in use',
  cacheTitle: 'Using local cache',
  versionsListTitle: 'All published versions',
  latestSectionTitle: 'Latest stable release',
  viewAllHistory: 'View all historical versions',
  noteNoPortableForOld: 'Early releases only provide the installer',
  close: 'Close',
  dataNote: 'Auto-synced fields: version, publish time, download links and file sizes, SHA-256 checksums, release notes, pre-release flag. Triggers: page load, tab refocus, every 10 minutes and manual refresh; on failure it falls back to the local cache and then the built-in build-time snapshot.',
  checksumTitle: 'File checksum (SHA-256)',
  checksumHint: 'After downloading, verify the file SHA-256 matches the selected version. On Windows run certutil -hashfile <file> SHA256 or Get-FileHash <file> -Algorithm SHA256.',
  copyChecksum: 'Copy checksum',
  copied: 'Copied',
  checksumMissing: 'This version does not provide a SHA-256 checksum.',
}

const ru: DownloadCopy = {
  pageTitle: 'Скачать SrcBox',
  pageLead: 'Выберите установщик или портативный ZIP. Последняя стабильная версия выбрана по умолчанию, также доступны любые предыдущие версии.',
  latestBadge: 'Последняя версия',
  historyBadge: 'Предыдущая версия',
  prereleaseBadge: 'Предрелиз',
  versionLabel: 'Версия',
  publishedLabel: 'Опубликовано',
  notesLabel: 'Примечания к выпуску',
  showNotes: 'Показать примечания',
  hideNotes: 'Скрыть примечания',
  installerTitle: 'Установщик Windows',
  installerDesc: 'Рекомендуется. Включает .NET 8 Desktop Runtime, готов к запуску после установки.',
  portableTitle: 'Портативный ZIP',
  portableDesc: 'Распакуйте и запускайте. Требуется установленный .NET 8 Desktop Runtime.',
  portableMissing: 'Для этой версии портативный ZIP не предусмотрен.',
  download: 'Скачать',
  downloadInstaller: 'Скачать установщик',
  downloadPortable: 'Скачать портативный ZIP',
  sourceLabel: 'Источник загрузки',
  changeSource: 'Сменить источник',
  sourceModalTitle: 'Выберите источник загрузки',
  sourceModalSubtitle: 'Выберите зеркало для этой загрузки. Выбор запоминается и может быть изменён в любой момент.',
  sourceDirectName: 'GitHub напрямую',
  sourceDirectDesc: 'Загрузка напрямую с github.com без узлов ускорения; самый надёжный вариант, если GitHub доступен.',
  sourceDirectTag: 'Напрямую',
  sourceProxyDesc: 'Зеркало ускорения загрузки GitHub для установщика и портативного ZIP; полная ссылка GitHub добавляется после адреса зеркала.',
  sourceProxyTag: 'Зеркало',
  sourceRecommendedTag: 'Рекомендуется',
  sourceCnDesc: 'Полная ссылка GitHub добавляется в виде https://gh.gh-proxy.cn/github/<полная ссылка GitHub>.',
  sourceListHint: 'Нажмите, чтобы сменить источник; кнопка «Копировать ссылку» копирует полный адрес загрузки для выбранного источника.',
  copyLink: 'Копировать ссылку',
  linkCopied: 'Скопировано',
  sourceConfirm: 'Подтвердить и скачать',
  sourceSave: 'Сохранить выбор',
  sourceSaved: (label) => `Выбран источник загрузки: ${label}`,
  cancel: 'Отмена',
  downloadingVia: 'Загрузка через',
  openRelease: 'Открыть GitHub Release',
  historyLink: 'История версий',
  historyTitle: 'История версий',
  historyLead: 'Все опубликованные версии SrcBox в порядке от новых к старым с ссылками для загрузки.',
  historyListHint: 'Отсортировано от новых к старым. Нажмите кнопку, чтобы скачать нужную версию через выбранный источник.',
  historyCount: (count) => `Опубликовано версий: ${count}`,
  backToDownload: 'К загрузке последней версии',
  selectVersion: 'Выберите версию',
  selectVersionHint: 'По умолчанию выбрана последняя версия; переключитесь на любую старую версию для загрузки.',
  syncLive: 'Данные о версиях синхронизированы с GitHub Releases',
  syncCache: 'Показаны локально кэшированные данные; обновление в фоне',
  syncFallback: 'Показаны встроенные данные; GitHub Releases недоступен',
  syncFailed: 'Не удалось синхронизировать данные; показаны резервные данные',
  syncRefreshing: 'Синхронизация данных…',
  refresh: 'Обновить',
  retry: 'Повторить',
  lastSynced: 'Последняя синхронизация',
  fallbackTitle: 'Используются резервные данные',
  cacheTitle: 'Используется локальный кэш',
  versionsListTitle: 'Все опубликованные версии',
  latestSectionTitle: 'Последняя стабильная версия',
  viewAllHistory: 'Все предыдущие версии',
  noteNoPortableForOld: 'Ранние версии содержат только установщик',
  close: 'Закрыть',
  dataNote: 'Автосинхронизируемые поля: версия, дата публикации, ссылки для загрузки и размеры файлов, контрольные суммы SHA-256, примечания к выпуску, флаг предрелиза. Триггеры: загрузка страницы, возврат вкладки в фокус, каждые 10 минут и ручное обновление; при ошибке используются локальный кэш и встроенный снимок сборки.',
  checksumTitle: 'Проверка файла (SHA-256)',
  checksumHint: 'После загрузки сверьте SHA-256 файла с выбранной версией. В Windows выполните certutil -hashfile <файл> SHA256 или Get-FileHash <файл> -Algorithm SHA256.',
  copyChecksum: 'Копировать',
  copied: 'Скопировано',
  checksumMissing: 'Для этой версии контрольная сумма SHA-256 не указана.',
}

export function getDownloadCopy(locale: string): DownloadCopy {
  const code = (locale || 'zh').toLowerCase()
  if (code === 'zh-tw' || code.startsWith('zh-tw-')) return zhTW
  if (code === 'zh' || code.startsWith('zh-')) return zh
  if (code === 'ru' || code.startsWith('ru-')) return ru
  return en
}
