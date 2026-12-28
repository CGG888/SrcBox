import { defineConfig } from 'vitepress'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'

function readAppVersion(): string {
  try {
    const csproj = readFileSync(resolve(process.cwd(), 'LibmpvIptvClient.csproj'), 'utf8')
    const match = csproj.match(/<Version>([^<]+)<\/Version>/)
    return match?.[1]?.trim() || '0.0.0'
  } catch {
    return '0.0.0'
  }
}

const appVersion = readAppVersion()

// https://vitepress.dev/reference/site-config
export default defineConfig({
  vite: {
    define: {
      __SRCBOX_VERSION__: JSON.stringify(appVersion),
    },
  },
  title: "SrcBox 源匣 基于 libmpv 内核的高性能 Windows IPTV 播放器",
  description: "A modern IPTV player based on libmpv",
  base: "/",
  appearance: 'force-dark',
  
  // Favicon configuration
  head: [
    ['link', { rel: 'icon', type: 'image/svg+xml', href: '/logo.svg' }]
  ],
  
  // Theme related configurations
  themeConfig: {
    logo: '/logo.svg',
    siteTitle: 'SrcBox',
    socialLinks: [
      { icon: 'github', link: 'https://github.com/CGG888/SrcBox' }
    ],
    footer: {
      message: 'Released under the MIT License.',
      copyright: 'Copyright © 2024-present CGG888'
    },
    search: {
      provider: 'local'
    }
  },

  // Internationalization
  locales: {
    root: {
      label: '简体中文',
      lang: 'zh',
      link: '/',
      themeConfig: {
        nav: [
          { text: '首页', link: '/' },
          { text: '指南', link: '/guide/' },
          { text: '下载', link: '/download/' },
          { text: '问题反馈', link: 'https://github.com/CGG888/SrcBox/issues' }
        ],
        sidebar: [
          {
            text: '📖 快速开始',
            items: [
              { text: '项目介绍', link: '/guide/introduction' },
              { text: '功能特性', link: '/guide/features' }
            ]
          },
          {
            text: '🎮 播放功能',
            items: [
              { text: '多屏播放', link: '/guide/multiscreen' },
              { text: '预约功能', link: '/guide/reminder' },
              { text: 'EPG 节目单', link: '/guide/epg' },
              { text: 'HTTP/RTSP Header', link: '/guide/http-headers' },
              { text: '回看与时移', link: '/guide/catchup-timeshift' },
              { text: '点播资源', link: '/guide/vod' },
              { text: '频道快照预览', link: '/guide/channel-preview' },
              { text: 'Web 远程控制', link: '/guide/web-remote' },
              { text: '苹果语音控制', link: '/guide/apple-voice-control' },
              { text: '安卓语音控制', link: '/guide/android-voice-control' }
            ]
          },
          {
            text: '⌨️ 快捷操作',
            items: [
              { text: '键盘快捷键', link: '/guide/keyboard-shortcuts' }
            ]
          },
          {
            text: '🔧 开发参考',
            items: [
              { text: '技术架构', link: '/guide/architecture' },
              { text: '开发指南', link: '/guide/development' },
              { text: '配置说明', link: '/guide/configuration' },
              { text: '国际化', link: '/guide/i18n' }
            ]
          },
          {
            text: '📌 其他',
            items: [
              { text: '路线图', link: '/guide/roadmap' },
              { text: '常见问题', link: '/guide/faq' }
            ]
          }
        ],
        outline: {
          label: '页面导航'
        },
        docFooter: {
          prev: '上一页',
          next: '下一页'
        },
        lastUpdated: {
          text: '最后更新于'
        },
        editLink: {
          pattern: 'https://github.com/CGG888/SrcBox/edit/main/docs/:path',
          text: '在 GitHub 上编辑此页'
        }
      }
    },
    'zh-TW': {
      label: '繁體中文',
      lang: 'zh-TW',
      link: '/zh-TW/',
      title: 'SrcBox 源匣 基於 libmpv 核心的高效能 Windows IPTV 播放器',
      description: '以 libmpv 為核心的現代 IPTV 播放器',
      themeConfig: {
        nav: [
          { text: '首頁', link: '/zh-TW/' },
          { text: '指南', link: '/zh-TW/guide/' },
          { text: '下載', link: '/zh-TW/download/' },
          { text: '問題反饋', link: 'https://github.com/CGG888/SrcBox/issues' }
        ],
        sidebar: [
          {
            text: '📖 快速開始',
            items: [
              { text: '專案介紹', link: '/zh-TW/guide/introduction' },
              { text: '功能特性', link: '/zh-TW/guide/features' }
            ]
          },
          {
            text: '🎮 播放功能',
            items: [
              { text: '多屏播放', link: '/zh-TW/guide/multiscreen' },
              { text: '預約功能', link: '/zh-TW/guide/reminder' },
              { text: 'EPG 節目單', link: '/zh-TW/guide/epg' },
              { text: 'HTTP/RTSP Header', link: '/zh-TW/guide/http-headers' },
              { text: '回看與時移', link: '/zh-TW/guide/catchup-timeshift' },
              { text: '點播資源', link: '/zh-TW/guide/vod' },
              { text: '頻道快照預覽', link: '/zh-TW/guide/channel-preview' },
              { text: 'Web 遠程控制', link: '/zh-TW/guide/web-remote' }
            ]
          },
          {
            text: '⌨️ 快捷操作',
            items: [
              { text: '鍵盤快捷鍵', link: '/zh-TW/guide/keyboard-shortcuts' }
            ]
          },
          {
            text: '🔧 開發參考',
            items: [
              { text: '技術架構', link: '/zh-TW/guide/architecture' },
              { text: '開發指南', link: '/zh-TW/guide/development' },
              { text: '配置說明', link: '/zh-TW/guide/configuration' },
              { text: '國際化', link: '/zh-TW/guide/i18n' }
            ]
          },
          {
            text: '📌 其他',
            items: [
              { text: '路線圖', link: '/zh-TW/guide/roadmap' },
              { text: '常見問題', link: '/zh-TW/guide/faq' }
            ]
          }
        ],
        outline: {
          label: '頁面導航'
        },
        footer: {
          message: '以 MIT 授權條款釋出。',
          copyright: 'Copyright © 2024-present CGG888'
        },
        docFooter: {
          prev: '上一頁',
          next: '下一頁'
        },
        lastUpdated: {
          text: '最後更新於'
        },
        darkModeSwitchLabel: '外觀',
        lightModeSwitchTitle: '切換為淺色模式',
        darkModeSwitchTitle: '切換為深色模式',
        sidebarMenuLabel: '選單',
        returnToTopLabel: '回到頂部',
        langMenuLabel: '語言',
        notFound: {
          title: '找不到頁面',
          quote: '您要找的頁面不存在或已被移除。',
          linkLabel: '前往首頁',
          linkText: '回到首頁'
        },
        editLink: {
          pattern: 'https://github.com/CGG888/SrcBox/edit/main/docs/:path',
          text: '在 GitHub 上編輯此頁'
        }
      }
    },
    en: {
      label: 'English',
      lang: 'en',
      link: '/en/',
      title: 'SrcBox · A high-performance Windows IPTV player powered by libmpv',
      themeConfig: {
        nav: [
          { text: 'Home', link: '/en/' },
          { text: 'Guide', link: '/en/guide/' },
          { text: 'Download', link: '/en/download/' },
          { text: 'Issues', link: 'https://github.com/CGG888/SrcBox/issues' }
        ],
        sidebar: [
          {
            text: '📖 Getting Started',
            items: [
              { text: 'Introduction', link: '/en/guide/introduction' },
              { text: 'Features', link: '/en/guide/features' }
            ]
          },
          {
            text: '🎮 Playback',
            items: [
              { text: 'Multi-Screen', link: '/en/guide/multiscreen' },
              { text: 'Reminder', link: '/en/guide/reminder' },
              { text: 'EPG', link: '/en/guide/epg' },
              { text: 'HTTP/RTSP Header', link: '/en/guide/http-headers' },
              { text: 'Catchup & Timeshift', link: '/en/guide/catchup-timeshift' },
              { text: 'VOD Sources', link: '/en/guide/vod' },
              { text: 'Channel Preview', link: '/en/guide/channel-preview' },
              { text: 'Web Remote', link: '/en/guide/web-remote' }
            ]
          },
          {
            text: '⌨️ Shortcuts',
            items: [
              { text: 'Keyboard Shortcuts', link: '/en/guide/keyboard-shortcuts' }
            ]
          },
          {
            text: '🔧 Development',
            items: [
              { text: 'Architecture', link: '/en/guide/architecture' },
              { text: 'Development', link: '/en/guide/development' },
              { text: 'Configuration', link: '/en/guide/configuration' },
              { text: 'Internationalization', link: '/en/guide/i18n' }
            ]
          },
          {
            text: '📌 More',
            items: [
              { text: 'Roadmap', link: '/en/guide/roadmap' },
              { text: 'FAQ', link: '/en/guide/faq' }
            ]
          }
        ],
        editLink: {
          pattern: 'https://github.com/CGG888/SrcBox/edit/main/docs/:path',
          text: 'Edit this page on GitHub'
        }
      }
    },
    ru: {
      label: 'Русский',
      lang: 'ru',
      link: '/ru/',
      title: 'SrcBox · Высокопроизводительный IPTV-плеер для Windows на базе libmpv',
      description: 'Современный IPTV-плеер на базе libmpv',
      themeConfig: {
        nav: [
          { text: 'Главная', link: '/ru/' },
          { text: 'Руководство', link: '/ru/guide/' },
          { text: 'Скачать', link: '/ru/download/' },
          { text: 'Проблемы', link: 'https://github.com/CGG888/SrcBox/issues' }
        ],
        sidebar: [
          {
            text: '📖 Быстрый старт',
            items: [
              { text: 'Обзор', link: '/ru/guide/introduction' },
              { text: 'Возможности', link: '/ru/guide/features' }
            ]
          },
          {
            text: '🎮 Воспроизведение',
            items: [
              { text: 'Мультиэкран', link: '/ru/guide/multiscreen' },
              { text: 'Напоминания', link: '/ru/guide/reminder' },
              { text: 'EPG', link: '/ru/guide/epg' },
              { text: 'HTTP/RTSP Header', link: '/ru/guide/http-headers' },
              { text: 'Архив и Timeshift', link: '/ru/guide/catchup-timeshift' },
              { text: 'VOD-источники', link: '/ru/guide/vod' },
              { text: 'Предпросмотр канала', link: '/ru/guide/channel-preview' },
              { text: 'Веб-пульт', link: '/ru/guide/web-remote' }
            ]
          },
          {
            text: '⌨️ Горячие клавиши',
            items: [
              { text: 'Клавиши', link: '/ru/guide/keyboard-shortcuts' }
            ]
          },
          {
            text: '🔧 Разработка',
            items: [
              { text: 'Архитектура', link: '/ru/guide/architecture' },
              { text: 'Разработка', link: '/ru/guide/development' },
              { text: 'Настройка', link: '/ru/guide/configuration' },
              { text: 'Интернационализация', link: '/ru/guide/i18n' }
            ]
          },
          {
            text: '📌 Другое',
            items: [
              { text: 'Дорожная карта', link: '/ru/guide/roadmap' },
              { text: 'FAQ', link: '/ru/guide/faq' }
            ]
          }
        ],
        outline: {
          label: 'Навигация'
        },
        footer: {
          message: 'Распространяется по лицензии MIT.',
          copyright: 'Copyright © 2024-present CGG888'
        },
        docFooter: {
          prev: 'Назад',
          next: 'Вперед'
        },
        lastUpdated: {
          text: 'Последнее обновление'
        },
        darkModeSwitchLabel: 'Тема',
        lightModeSwitchTitle: 'Переключить на светлую тему',
        darkModeSwitchTitle: 'Переключить на тёмную тему',
        sidebarMenuLabel: 'Меню',
        returnToTopLabel: 'Наверх',
        langMenuLabel: 'Язык',
        notFound: {
          title: 'Страница не найдена',
          quote: 'Запрошенная страница не существует или была удалена.',
          linkLabel: 'Перейти на главную',
          linkText: 'На главную'
        },
        editLink: {
          pattern: 'https://github.com/CGG888/SrcBox/edit/main/docs/:path',
          text: 'Редактировать на GitHub'
        }
      }
    }
  }
})
