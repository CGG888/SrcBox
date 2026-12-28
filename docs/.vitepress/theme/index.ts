// .vitepress/theme/index.ts
import DefaultTheme from 'vitepress/theme'
import { h } from 'vue'
import './custom.css'

// Custom components - available in all pages
import HomeHero from './components/HomeHero.vue'
import VideoShowcase from './components/VideoShowcase.vue'
import FeatureGrid from './components/FeatureGrid.vue'
import ScreenshotGallery from './components/ScreenshotGallery.vue'
import TechStack from './components/TechStack.vue'
import HelpSection from './components/HelpSection.vue'
import NavDownload from './components/NavDownload.vue'
import Disclaimer from './components/Disclaimer.vue'
import DownloadPage from './components/DownloadPage.vue'
import DownloadHistoryPage from './components/DownloadHistoryPage.vue'
import GuideOverview from './components/GuideOverview.vue'

export default {
  extends: DefaultTheme,
  enhanceApp({ app }) {
    // Register components globally for use in markdown
    app.component('HomeHero', HomeHero)
    app.component('VideoShowcase', VideoShowcase)
    app.component('FeatureGrid', FeatureGrid)
    app.component('ScreenshotGallery', ScreenshotGallery)
    app.component('TechStack', TechStack)
    app.component('HelpSection', HelpSection)
    app.component('DownloadPage', DownloadPage)
    app.component('DownloadHistoryPage', DownloadHistoryPage)
    app.component('GuideOverview', GuideOverview)
  },
  Layout() {
    return h(DefaultTheme.Layout, null, {
      'nav-bar-content-after': () => h(NavDownload),
      'layout-bottom': () => h(Disclaimer)
    })
  }
}
