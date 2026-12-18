<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { useData } from 'vitepress'
import UiIcon from './UiIcon.vue'

const show = ref(false)
const acceptButton = ref<HTMLButtonElement | null>(null)
const { lang } = useData()
let showTimer: ReturnType<typeof setTimeout> | undefined

const i18n = {
  zh: {
    title: '郑重声明',
    point1: '1. 本页面展示的所有视频、截图及演示画面仅作<strong>功能展示用途</strong>，并非实际可播放或可用的媒体资源。',
    point2: '2. 本项目不提供任何 m3u 播放列表文件及其中包含的频道数据，亦不对第三方数据源负责。',
    footer: 'SrcBox 仅作为一个开源的播放器工具，用户需自行寻找合法的播放源。请遵守当地法律法规。',
    button: '我已知晓'
  },
  'zh-TW': {
    title: '重要聲明',
    point1: '1. 本頁面展示的所有影片、截圖及示範畫面僅作<strong>功能展示用途</strong>，並非實際可播放或可用的媒體資源。',
    point2: '2. 本專案不提供任何 m3u 播放清單檔案及其中包含的頻道資料，亦不對第三方資料來源負責。',
    footer: 'SrcBox 僅作為開源播放器工具，使用者需自行尋找合法的播放來源。請遵守所在地法律與相關規範。',
    button: '我已了解'
  },
  en: {
    title: 'Disclaimer',
    point1: '1. All videos, screenshots, and demos shown on this page are for <strong>functional demonstration purposes only</strong> and are not actual playable media resources.',
    point2: '2. This project does not provide any m3u playlist files or channel data, nor is it responsible for any third-party data sources.',
    footer: 'SrcBox is an open-source player tool only. Users must find legal playback sources themselves. Please comply with local laws and regulations.',
    button: 'I Understand'
  },
  ru: {
    title: 'Отказ от ответственности',
    point1: '1. Все видео, скриншоты и демонстрации на этой странице предназначены <strong>только для демонстрации функций</strong> и не являются реальными воспроизводимыми медиаресурсами.',
    point2: '2. Проект не предоставляет никаких плейлистов m3u и данных каналов и не несёт ответственности за сторонние источники данных.',
    footer: 'SrcBox — это лишь инструмент с открытым исходным кодом. Пользователь должен самостоятельно найти легальные источники воспроизведения. Пожалуйста, соблюдайте местные законы и правила.',
    button: 'Я понял'
  }
}

const currentText = computed(() => {
  const code = (lang.value || 'en').toLowerCase()
  if (code === 'zh-tw' || code.startsWith('zh-tw-')) return i18n['zh-TW']
  if (code === 'zh' || code.startsWith('zh-')) return i18n.zh
  if (code === 'ru' || code.startsWith('ru-')) return i18n.ru
  return i18n.en
})

function closeDisclaimer() {
  show.value = false
  localStorage.setItem('iptv-player-disclaimer-accepted', 'true')
}

onMounted(() => {
  try {
    if (!localStorage.getItem('iptv-player-disclaimer-accepted')) {
      showTimer = setTimeout(async () => {
        show.value = true
        await nextTick()
        acceptButton.value?.focus()
      }, 500)
    }
  } catch {
    // Storage can be unavailable in hardened browser contexts.
  }
})

onUnmounted(() => {
  if (showTimer) clearTimeout(showTimer)
})
</script>

<template>
  <Transition name="disclaimer-modal">
    <div v-if="show" class="disclaimer-overlay">
      <div
        class="disclaimer-modal"
        role="alertdialog"
        aria-modal="true"
        aria-labelledby="disclaimer-title"
        aria-describedby="disclaimer-body"
      >
        <div class="disclaimer-header">
          <span class="disclaimer-icon"><UiIcon name="shield" :size="22" :stroke-width="1.7" /></span>
          <span class="disclaimer-title" id="disclaimer-title">{{ currentText.title }}</span>
        </div>

        <div class="disclaimer-content" id="disclaimer-body">
          <p class="highlight-text" v-html="currentText.point1"></p>
          <div class="critical-warning">
            <strong>{{ currentText.point2 }}</strong>
          </div>
          <p class="secondary-text">{{ currentText.footer }}</p>
        </div>

        <div class="disclaimer-actions">
          <button
            ref="acceptButton"
            type="button"
            class="accept-btn"
            @click="closeDisclaimer"
          >
            <UiIcon name="check" :size="18" :stroke-width="2.1" />
            <span>{{ currentText.button }}</span>
          </button>
        </div>
      </div>
    </div>
  </Transition>
</template>

<style scoped>
.disclaimer-overlay {
  position: fixed;
  inset: 0;
  z-index: 2400;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 22px;
  background: rgba(2, 6, 13, 0.79);
  backdrop-filter: blur(14px);
  -webkit-backdrop-filter: blur(14px);
}

.disclaimer-modal {
  position: relative;
  width: min(570px, 100%);
  max-height: calc(100vh - 44px);
  max-height: calc(100dvh - 44px);
  overflow-x: hidden;
  overflow-y: auto;
  border: 1px solid rgba(150, 186, 229, 0.2);
  border-radius: 22px;
  color: #d5e1f1;
  background:
    radial-gradient(ellipse 70% 55% at 100% 0%, rgba(126, 240, 209, 0.085), transparent 70%),
    linear-gradient(155deg, #0d1c2f 0%, #091423 58%, #081220 100%);
  box-shadow:
    0 48px 110px -24px rgba(0, 0, 0, 0.92),
    0 0 90px -40px rgba(82, 211, 194, 0.4),
    inset 0 1px 0 rgba(255, 255, 255, 0.065);
}

.disclaimer-modal::before {
  content: '';
  position: absolute;
  top: 0;
  left: 28px;
  width: 84px;
  height: 1px;
  background: linear-gradient(90deg, #8cecd7, transparent);
}

.disclaimer-header {
  display: flex;
  align-items: center;
  gap: 13px;
  padding: 25px 28px 20px;
}

.disclaimer-icon {
  display: grid;
  place-items: center;
  flex: none;
  width: 42px;
  height: 42px;
  border: 1px solid rgba(255, 209, 142, 0.2);
  border-radius: 12px;
  color: #ffd492;
  background: rgba(255, 205, 139, 0.085);
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.06);
}

.disclaimer-title {
  color: #f1f6ff;
  font-size: 21px;
  font-weight: 700;
  line-height: 1.45;
  letter-spacing: 0.005em;
}

.disclaimer-content {
  padding: 0 28px 5px;
  font-size: 15px;
  line-height: 1.88;
}

.highlight-text {
  margin: 0;
  color: #c5d4e7;
}

.highlight-text :deep(strong) {
  color: #f0f6ff;
  font-weight: 650;
}

.critical-warning {
  margin: 16px 0 0;
  padding: 14px 16px;
  border: 1px solid rgba(255, 151, 175, 0.15);
  border-left: 2px solid #ff9ab2;
  border-radius: 4px 12px 12px 4px;
  color: #ffd3db;
  background: rgba(255, 143, 168, 0.07);
  font-size: 15px;
  line-height: 1.85;
}

.critical-warning strong {
  font-weight: 600;
}

.secondary-text {
  margin: 16px 0 0;
  color: #91a8c2;
  font-size: 13.5px;
  line-height: 1.85;
}

.disclaimer-actions {
  display: flex;
  justify-content: flex-end;
  padding: 22px 28px 27px;
}

.accept-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  min-height: 46px;
  padding: 0 25px;
  border: 0;
  border-radius: 12px;
  color: #05231f;
  background: linear-gradient(135deg, #a5f4e0 0%, #77e5d5 100%);
  box-shadow:
    0 12px 28px -12px rgba(100, 226, 204, 0.55),
    inset 0 1px 0 rgba(255, 255, 255, 0.48);
  font: inherit;
  font-size: 15px;
  font-weight: 700;
  line-height: 1;
  letter-spacing: 0.01em;
  cursor: pointer;
  transition: transform 0.22s ease, box-shadow 0.22s ease, filter 0.22s ease;
}

.accept-btn:hover {
  filter: brightness(1.045);
  transform: translateY(-1px);
  box-shadow:
    0 16px 32px -12px rgba(100, 226, 204, 0.62),
    inset 0 1px 0 rgba(255, 255, 255, 0.55);
}

.accept-btn:active {
  transform: translateY(0);
}

.accept-btn:focus-visible {
  outline: 2px solid #97f1df;
  outline-offset: 3px;
}

.disclaimer-modal-enter-active,
.disclaimer-modal-leave-active {
  transition: opacity 0.24s ease;
}

.disclaimer-modal-enter-active .disclaimer-modal,
.disclaimer-modal-leave-active .disclaimer-modal {
  transition: transform 0.3s cubic-bezier(0.2, 0.8, 0.2, 1), opacity 0.24s ease;
}

.disclaimer-modal-enter-from,
.disclaimer-modal-leave-to {
  opacity: 0;
}

.disclaimer-modal-enter-from .disclaimer-modal,
.disclaimer-modal-leave-to .disclaimer-modal {
  opacity: 0;
  transform: translateY(12px) scale(0.975);
}

@media (max-width: 560px) {
  .disclaimer-overlay {
    padding: 14px;
  }

  .disclaimer-modal {
    max-height: calc(100vh - 28px);
    max-height: calc(100dvh - 28px);
    border-radius: 19px;
  }

  .disclaimer-header {
    gap: 11px;
    padding: 21px 20px 17px;
  }

  .disclaimer-icon {
    width: 38px;
    height: 38px;
    border-radius: 11px;
  }

  .disclaimer-title {
    font-size: 19px;
  }

  .disclaimer-content {
    padding: 0 20px 4px;
    font-size: 14.5px;
    line-height: 1.85;
  }

  .critical-warning {
    margin-top: 14px;
    padding: 12px 13px;
    font-size: 14.5px;
  }

  .secondary-text {
    margin-top: 14px;
    font-size: 13.5px;
  }

  .disclaimer-actions {
    padding: 19px 20px 22px;
  }

  .accept-btn {
    width: 100%;
    min-height: 47px;
  }
}

@media (prefers-reduced-motion: reduce) {
  .disclaimer-modal-enter-active,
  .disclaimer-modal-leave-active,
  .disclaimer-modal-enter-active .disclaimer-modal,
  .disclaimer-modal-leave-active .disclaimer-modal {
    transition: none;
  }
}
</style>
