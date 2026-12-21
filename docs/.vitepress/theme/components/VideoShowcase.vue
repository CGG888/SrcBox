<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import UiIcon from './UiIcon.vue'
import { getHomeCopy, guideHref, type HomeLocale } from './homeCopy'

const props = withDefaults(defineProps<{ locale?: HomeLocale }>(), { locale: 'zh' })
const copy = computed(() => getHomeCopy(props.locale))
const items = computed(() => copy.value.demo.items)
const totalLabel = computed(() => String(items.value.length).padStart(2, '0'))

const activeId = ref(items.value[0].id)
const activeIndex = computed(() => items.value.findIndex((item) => item.id === activeId.value))
const active = computed(() => items.value[activeIndex.value] || items.value[0])
const videoRef = ref<HTMLVideoElement | null>(null)
const isPlaying = ref(false)

watch(activeId, () => {
  isPlaying.value = false
})

async function selectDemo(id: string) {
  if (id === activeId.value) return
  videoRef.value?.pause()
  isPlaying.value = false
  activeId.value = id
  await nextTick()
}

async function togglePlayback() {
  const video = videoRef.value
  if (!video) return

  if (isPlaying.value) {
    video.pause()
    isPlaying.value = false
    return
  }

  try {
    // Demo recordings are intentionally silent; every replay starts from the first frame.
    video.currentTime = 0
    await video.play()
    isPlaying.value = true
  } catch {
    isPlaying.value = false
  }
}

function handlePause() {
  isPlaying.value = false
}
</script>

<template>
  <section id="demo" class="sb-section demo-section">
    <div class="sb-container">
      <header class="sb-section-head">
        <div class="sb-heading">
          <p class="sb-eyebrow"><span class="sb-eyebrow-dash"></span>{{ copy.demo.eyebrow }}</p>
          <h2 class="sb-title">{{ copy.demo.title }}</h2>
        </div>
        <p class="sb-lead">{{ copy.demo.lead }}</p>
      </header>

      <div class="demo-shell">
        <div class="demo-stage">
          <div class="demo-frame">
            <video
              ref="videoRef"
              :key="active.id"
              :src="active.src"
              :poster="active.poster"
              :aria-label="active.alt"
              muted
              playsinline
              preload="none"
              @click="togglePlayback"
              @pause="handlePause"
              @ended="handlePause"
            ></video>

            <span class="demo-status">
              <span class="status-dot" aria-hidden="true"></span>
              {{ copy.demo.mutedLabel }}
            </span>

            <button
              v-if="!isPlaying"
              type="button"
              class="demo-play"
              :aria-label="`${copy.demo.playLabel}: ${active.alt}`"
              @click="togglePlayback"
            >
              <span class="play-ring"></span>
              <span class="play-disc"><UiIcon name="play" :size="27" /></span>
            </button>
          </div>
        </div>

        <div class="demo-panel">
          <div class="demo-tabs" role="tablist" :aria-label="copy.demo.eyebrow">
            <button
              v-for="(item, index) in items"
              :id="`demo-tab-${item.id}`"
              :key="item.id"
              type="button"
              role="tab"
              class="demo-tab"
              :class="{ 'is-active': activeId === item.id }"
              :aria-selected="activeId === item.id"
              :aria-controls="`demo-panel-${item.id}`"
              :tabindex="activeId === item.id ? 0 : -1"
              @click="selectDemo(item.id)"
            >
              <span class="tab-index">0{{ index + 1 }}</span>
              <span>{{ item.tab }}</span>
            </button>
          </div>

          <div
            :id="`demo-panel-${active.id}`"
            class="demo-detail"
            role="tabpanel"
            :aria-labelledby="`demo-tab-${active.id}`"
            :key="active.id"
          >
            <span class="detail-count">0{{ activeIndex + 1 }} <i>/ {{ totalLabel }}</i></span>
            <h3>{{ active.title }}</h3>
            <p>{{ active.description }}</p>
            <ul class="detail-points">
              <li v-for="bullet in active.bullets" :key="bullet">
                <span class="point-check"><UiIcon name="check" :size="14" :stroke-width="2.2" /></span>
                <span>{{ bullet }}</span>
              </li>
            </ul>
            <a class="sb-text-link" :href="guideHref(locale, active.guide)">
              <span>{{ copy.demo.detailLink }}</span>
              <UiIcon name="arrow-right" :size="16" />
            </a>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.demo-section {
  padding-top: 132px;
}

.demo-shell {
  display: grid;
  grid-template-columns: minmax(0, 1.75fr) minmax(290px, 1fr);
  gap: 0;
  overflow: hidden;
  border: 1px solid var(--sb-border);
  border-radius: var(--sb-radius);
  background:
    radial-gradient(ellipse 60% 80% at 0% 100%, rgba(72, 204, 192, 0.08), transparent 64%),
    linear-gradient(135deg, #0a1727 0%, #081422 52%, #070f1d 100%);
  box-shadow:
    0 40px 80px -48px rgba(0, 0, 0, 0.85),
    inset 0 1px 0 rgba(255, 255, 255, 0.035);
}

.demo-stage {
  min-width: 0;
  padding: 18px 0 18px 18px;
}

.demo-frame {
  position: relative;
  overflow: hidden;
  height: 100%;
  min-height: 280px;
  border: 1px solid rgba(139, 174, 220, 0.18);
  border-radius: 16px;
  background: #02060c;
  box-shadow: 0 22px 48px -24px rgba(0, 0, 0, 0.9);
}

.demo-frame video {
  display: block;
  width: 100%;
  height: 100%;
  aspect-ratio: 16 / 9;
  object-fit: contain;
  background: #02060c;
  cursor: pointer;
}

.demo-status {
  position: absolute;
  top: 14px;
  right: 14px;
  display: inline-flex;
  align-items: center;
  gap: 8px;
  padding: 6px 11px;
  border: 1px solid rgba(156, 188, 228, 0.16);
  border-radius: 999px;
  color: #c2d1e3;
  background: rgba(4, 11, 20, 0.72);
  font-size: 13px;
  font-weight: 500;
  line-height: 1.4;
  letter-spacing: 0.01em;
  white-space: nowrap;
  pointer-events: none;
  backdrop-filter: blur(10px);
  -webkit-backdrop-filter: blur(10px);
}

.status-dot {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: #ff8fa8;
  box-shadow: 0 0 10px rgba(255, 143, 168, 0.65);
}

.demo-play {
  position: absolute;
  top: 50%;
  left: 50%;
  display: grid;
  place-items: center;
  width: 82px;
  height: 82px;
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: transparent;
  color: #04201c;
  cursor: pointer;
  transform: translate(-50%, -50%);
  transition: transform 0.28s cubic-bezier(0.2, 0.8, 0.2, 1);
}

.play-ring {
  position: absolute;
  inset: 0;
  border: 1px solid rgba(141, 244, 222, 0.32);
  border-radius: inherit;
  background: rgba(6, 20, 30, 0.32);
  animation: play-ripple 2.8s ease-out infinite;
}

.play-disc {
  position: relative;
  display: grid;
  place-items: center;
  width: 66px;
  height: 66px;
  border-radius: 50%;
  background: linear-gradient(135deg, #a4f4df 0%, #72e3d5 100%);
  box-shadow:
    0 16px 32px -10px rgba(0, 0, 0, 0.72),
    0 0 28px -4px rgba(110, 235, 212, 0.46),
    inset 0 1px 0 rgba(255, 255, 255, 0.55);
  transition: transform 0.28s cubic-bezier(0.2, 0.8, 0.2, 1), box-shadow 0.28s ease;
}

.play-disc :deep(.ui-icon) {
  margin-left: 4px;
}

.demo-play:hover {
  transform: translate(-50%, -50%) scale(1.06);
}

.demo-play:hover .play-disc {
  box-shadow:
    0 18px 34px -10px rgba(0, 0, 0, 0.75),
    0 0 40px -2px rgba(126, 240, 209, 0.62),
    inset 0 1px 0 rgba(255, 255, 255, 0.6);
}

.demo-play:active {
  transform: translate(-50%, -50%) scale(0.98);
}

@keyframes play-ripple {
  0% {
    opacity: 0.9;
    transform: scale(0.98);
  }
  70%,
  100% {
    opacity: 0;
    transform: scale(1.45);
  }
}

.demo-panel {
  display: flex;
  flex-direction: column;
  min-width: 0;
  padding: 30px 32px 30px 30px;
}

.demo-tabs {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px;
  padding-bottom: 24px;
  border-bottom: 1px solid rgba(145, 178, 220, 0.11);
}

.demo-tab {
  display: inline-flex;
  align-items: center;
  justify-content: flex-start;
  min-width: 0;
  gap: 7px;
  padding: 7px 12px 7px 9px;
  border: 1px solid rgba(149, 178, 218, 0.15);
  border-radius: 999px;
  color: var(--sb-text-soft);
  background: rgba(10, 23, 39, 0.52);
  font: inherit;
  font-size: 13.5px;
  font-weight: 550;
  line-height: 1.45;
  white-space: nowrap;
  cursor: pointer;
  transition: color 0.22s ease, border-color 0.22s ease, background-color 0.22s ease;
}

.demo-tab:hover {
  color: #ecf6ff;
  border-color: rgba(126, 240, 209, 0.32);
}

.demo-tab:focus-visible {
  outline: 2px solid var(--sb-mint);
  outline-offset: 2px;
}

.tab-index {
  color: #7089a4;
  font-size: 12.5px;
  font-weight: 700;
  font-variant-numeric: tabular-nums;
  letter-spacing: 0.03em;
  transition: color 0.22s ease;
}

.demo-tab.is-active {
  color: #e3fff8;
  border-color: rgba(126, 240, 209, 0.38);
  background: rgba(100, 224, 202, 0.1);
}

.demo-tab.is-active .tab-index {
  color: #7debd6;
}

.demo-detail {
  display: flex;
  flex: 1;
  flex-direction: column;
  align-items: flex-start;
  padding-top: 26px;
  animation: detail-in 0.4s ease both;
}

@keyframes detail-in {
  from {
    opacity: 0;
    transform: translateY(7px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}

.detail-count {
  color: #80efd9;
  font-size: 13px;
  font-weight: 700;
  font-variant-numeric: tabular-nums;
  letter-spacing: 0.09em;
}

.detail-count i {
  color: #647d98;
  font-style: normal;
  font-weight: 600;
}

.demo-detail h3 {
  margin: 13px 0 0;
  color: #f1f6ff;
  font-size: clamp(23px, 2vw, 28px);
  font-weight: 750;
  line-height: 1.38;
  letter-spacing: -0.015em;
  text-wrap: balance;
}

.demo-detail p {
  margin: 14px 0 0;
  color: var(--sb-text-soft);
  font-size: 15px;
  line-height: 1.9;
}

.detail-points {
  display: flex;
  flex-direction: column;
  gap: 9px;
  margin: 20px 0 0;
  padding: 0;
  list-style: none;
}

.detail-points li {
  display: flex;
  align-items: flex-start;
  gap: 9px;
  color: #cbd9eb;
  font-size: 14px;
  line-height: 1.65;
}

.point-check {
  display: grid;
  place-items: center;
  flex: none;
  width: 19px;
  height: 19px;
  margin-top: 2px;
  border-radius: 6px;
  color: #86f0da;
  background: rgba(126, 240, 209, 0.1);
}

.demo-detail .sb-text-link {
  margin-top: auto;
  padding-top: 24px;
}

@media (max-width: 1050px) {
  .demo-shell {
    grid-template-columns: 1fr;
  }

  .demo-stage {
    padding: 18px 18px 0;
  }

  .demo-frame {
    aspect-ratio: 16 / 9;
    min-height: 0;
  }

  .demo-panel {
    padding: 24px 28px 28px;
  }

  .demo-tabs {
    padding-bottom: 20px;
  }

  .demo-detail {
    padding-top: 22px;
  }

  .demo-detail h3 {
    font-size: clamp(23px, 3vw, 30px);
  }

  .demo-detail .sb-text-link {
    margin-top: 22px;
    padding-top: 0;
  }
}

@media (max-width: 560px) {
  .demo-section {
    padding-top: 84px;
  }

  .demo-shell {
    border-radius: 20px;
  }

  .demo-stage {
    padding: 10px 10px 0;
  }

  .demo-frame {
    border-radius: 12px;
  }

  .demo-play {
    width: 68px;
    height: 68px;
  }

  .play-disc {
    width: 55px;
    height: 55px;
  }

  .demo-status {
    top: 10px;
    right: 10px;
    gap: 6px;
    padding: 4px 8px;
    font-size: 12.5px;
  }

  .demo-panel {
    padding: 20px 20px 24px;
  }

  .demo-tabs {
    gap: 6px;
    padding-bottom: 18px;
  }

  .demo-tab {
    gap: 6px;
    padding: 6px 10px 6px 8px;
    font-size: 13px;
  }

  .tab-index {
    font-size: 12px;
  }

  .demo-detail {
    padding-top: 20px;
  }

  .demo-detail p {
    font-size: 14.5px;
    line-height: 1.85;
  }

  .detail-points li {
    font-size: 13.5px;
  }
}

@media (prefers-reduced-motion: reduce) {
  .play-ring {
    animation: none;
    opacity: 0.65;
  }

  .demo-detail {
    animation: none;
  }
}
</style>
