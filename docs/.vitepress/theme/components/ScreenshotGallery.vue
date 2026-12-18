<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import UiIcon from './UiIcon.vue'
import { getHomeCopy, type GalleryItem, type HomeLocale } from './homeCopy'

const props = withDefaults(defineProps<{ locale?: HomeLocale }>(), { locale: 'zh' })
const copy = computed(() => getHomeCopy(props.locale))

// Two balanced editorial columns keep every screenshot at its native aspect ratio.
const columns = computed<{ item: GalleryItem; index: number }[][]>(() => {
  const entries = copy.value.gallery.items.map((item, index) => ({ item, index }))
  return [entries.filter((_, index) => index % 2 === 0), entries.filter((_, index) => index % 2 === 1)]
})

const lightboxVisible = ref(false)
const currentIndex = ref(0)
const closeButton = ref<HTMLButtonElement | null>(null)
let previousFocus: HTMLElement | null = null

const current = computed(() => copy.value.gallery.items[currentIndex.value])
const counter = computed(() => {
  const pad = (value: number) => String(value).padStart(2, '0')
  return `${pad(currentIndex.value + 1)} / ${pad(copy.value.gallery.items.length)}`
})

async function openLightbox(index: number) {
  previousFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null
  currentIndex.value = index
  lightboxVisible.value = true
  document.body.style.overflow = 'hidden'
  await nextTick()
  closeButton.value?.focus()
}

function closeLightbox() {
  if (!lightboxVisible.value) return
  lightboxVisible.value = false
  document.body.style.overflow = ''
  previousFocus?.focus()
}

function showRelative(step: number) {
  const total = copy.value.gallery.items.length
  currentIndex.value = (currentIndex.value + step + total) % total
}

function handleKeydown(event: KeyboardEvent) {
  if (!lightboxVisible.value) return
  if (event.key === 'Escape') {
    event.preventDefault()
    closeLightbox()
  } else if (event.key === 'ArrowLeft') {
    event.preventDefault()
    showRelative(-1)
  } else if (event.key === 'ArrowRight') {
    event.preventDefault()
    showRelative(1)
  }
}

onMounted(() => document.addEventListener('keydown', handleKeydown))
onUnmounted(() => {
  document.removeEventListener('keydown', handleKeydown)
  document.body.style.overflow = ''
})
</script>

<template>
  <section id="gallery" class="sb-section gallery-section">
    <div class="sb-container">
      <header class="sb-section-head">
        <div class="sb-heading">
          <p class="sb-eyebrow"><span class="sb-eyebrow-dash"></span>{{ copy.gallery.eyebrow }}</p>
          <h2 class="sb-title">{{ copy.gallery.title }}</h2>
        </div>
        <p class="sb-lead">{{ copy.gallery.lead }}</p>
      </header>

      <div class="gallery-columns">
        <div v-for="(column, columnIndex) in columns" :key="columnIndex" class="gallery-column">
          <figure v-for="{ item, index } in column" :key="item.id" class="gallery-card">
            <button
              type="button"
              class="gallery-media"
              :aria-label="`${copy.gallery.expandLabel}: ${item.title}`"
              @click="openLightbox(index)"
            >
              <img
                :src="item.src"
                :alt="item.alt"
                :width="1600"
                :height="1000"
                loading="lazy"
                decoding="async"
              />
              <span class="gallery-shade" aria-hidden="true"></span>
              <span class="gallery-index" aria-hidden="true">0{{ index + 1 }}</span>
              <span class="gallery-enlarge">
                <UiIcon name="expand" :size="15" />
                <span>{{ copy.gallery.expandLabel }}</span>
              </span>
            </button>
            <figcaption>
              <h3>{{ item.title }}</h3>
              <p>{{ item.description }}</p>
            </figcaption>
          </figure>
        </div>
      </div>
    </div>

    <Teleport to="body">
      <Transition name="lightbox">
        <div
          v-if="lightboxVisible && current"
          class="gallery-lightbox"
          role="dialog"
          aria-modal="true"
          :aria-label="current.title"
          @click.self="closeLightbox"
        >
          <div class="lightbox-shell">
            <div class="lightbox-bar">
              <div class="lightbox-title">
                <span class="lightbox-count">{{ counter }}</span>
                <strong>{{ current.title }}</strong>
              </div>
              <button
                ref="closeButton"
                type="button"
                class="lightbox-iconbtn"
                :aria-label="copy.gallery.closeLabel"
                @click="closeLightbox"
              >
                <UiIcon name="close" :size="21" />
              </button>
            </div>

            <div class="lightbox-stage" @click.self="closeLightbox">
              <button
                type="button"
                class="lightbox-iconbtn lightbox-nav lightbox-prev"
                :aria-label="copy.gallery.prevLabel"
                @click="showRelative(-1)"
              >
                <UiIcon name="chevron-left" :size="24" />
              </button>
              <Transition name="lightbox-image" mode="out-in">
                <img
                  :key="current.src"
                  class="lightbox-image"
                  :src="current.src"
                  :alt="current.alt"
                  decoding="async"
                />
              </Transition>
              <button
                type="button"
                class="lightbox-iconbtn lightbox-nav lightbox-next"
                :aria-label="copy.gallery.nextLabel"
                @click="showRelative(1)"
              >
                <UiIcon name="chevron-right" :size="24" />
              </button>
            </div>

            <p class="lightbox-desc">{{ current.description }}</p>
          </div>
        </div>
      </Transition>
    </Teleport>
  </section>
</template>

<style scoped>
.gallery-section {
  position: relative;
}

.gallery-columns {
  display: grid;
  grid-template-columns: minmax(0, 1.07fr) minmax(0, 0.93fr);
  align-items: start;
  gap: 28px;
}

.gallery-column {
  display: flex;
  flex-direction: column;
  gap: 42px;
  min-width: 0;
}

.gallery-card {
  margin: 0;
  min-width: 0;
}

.gallery-media {
  position: relative;
  display: block;
  width: 100%;
  padding: 0;
  overflow: hidden;
  border: 1px solid rgba(150, 184, 228, 0.17);
  border-radius: 20px;
  background: #08111e;
  color: inherit;
  cursor: zoom-in;
  box-shadow:
    0 34px 64px -38px rgba(0, 0, 0, 0.9),
    0 0 0 1px rgba(4, 9, 17, 0.7);
  transition: transform 0.45s cubic-bezier(0.2, 0.8, 0.2, 1), border-color 0.35s ease, box-shadow 0.45s ease;
}

.gallery-media img {
  display: block;
  width: 100%;
  height: auto;
  transition: transform 0.65s cubic-bezier(0.2, 0.8, 0.2, 1);
}

.gallery-shade {
  position: absolute;
  inset: 0;
  background: linear-gradient(180deg, rgba(2, 7, 13, 0.2) 0%, transparent 28%, transparent 68%, rgba(2, 7, 13, 0.34) 100%);
  opacity: 0.55;
  pointer-events: none;
  transition: opacity 0.35s ease;
}

.gallery-index {
  position: absolute;
  top: 16px;
  left: 16px;
  display: grid;
  place-items: center;
  min-width: 36px;
  height: 29px;
  padding: 0 9px;
  border: 1px solid rgba(164, 197, 236, 0.18);
  border-radius: 9px;
  color: #d5e7f7;
  background: rgba(4, 12, 22, 0.64);
  font-size: 12.5px;
  font-weight: 700;
  font-variant-numeric: tabular-nums;
  letter-spacing: 0.06em;
  backdrop-filter: blur(12px);
  -webkit-backdrop-filter: blur(12px);
  pointer-events: none;
}

.gallery-enlarge {
  position: absolute;
  right: 16px;
  bottom: 16px;
  display: inline-flex;
  align-items: center;
  gap: 7px;
  padding: 8px 13px;
  border: 1px solid rgba(160, 191, 230, 0.2);
  border-radius: 10px;
  color: #eff8ff;
  background: rgba(5, 14, 25, 0.78);
  font-size: 13px;
  font-weight: 550;
  line-height: 1.4;
  backdrop-filter: blur(14px);
  -webkit-backdrop-filter: blur(14px);
  opacity: 0;
  transform: translateY(6px);
  transition: opacity 0.3s ease, transform 0.3s ease, border-color 0.3s ease;
  pointer-events: none;
}

.gallery-enlarge :deep(.ui-icon) {
  color: #8cebd9;
}

.gallery-media:hover,
.gallery-media:focus-visible {
  transform: translateY(-4px);
  border-color: rgba(126, 240, 209, 0.34);
  box-shadow:
    0 42px 72px -36px rgba(0, 0, 0, 0.94),
    0 0 52px -26px rgba(90, 222, 205, 0.42),
    0 0 0 1px rgba(6, 14, 24, 0.8);
}

.gallery-media:hover img,
.gallery-media:focus-visible img {
  transform: scale(1.025);
}

.gallery-media:hover .gallery-shade,
.gallery-media:focus-visible .gallery-shade {
  opacity: 1;
}

.gallery-media:hover .gallery-enlarge,
.gallery-media:focus-visible .gallery-enlarge {
  opacity: 1;
  transform: translateY(0);
  border-color: rgba(126, 240, 209, 0.34);
}

.gallery-media:focus-visible {
  outline: 2px solid var(--sb-mint);
  outline-offset: 4px;
}

.gallery-card figcaption {
  display: flex;
  flex-direction: column;
  padding: 0 2px;
}

.gallery-card h3 {
  margin: 21px 0 0;
  color: #edf4ff;
  font-size: 19px;
  font-weight: 700;
  line-height: 1.5;
  letter-spacing: -0.01em;
}

.gallery-card figcaption p {
  margin: 7px 0 0;
  color: #94a9c3;
  font-size: 14.5px;
  line-height: 1.8;
}

/* Full-screen preview */
.gallery-lightbox {
  position: fixed;
  inset: 0;
  z-index: 2200;
  display: grid;
  place-items: center;
  padding: 28px;
  background: rgba(2, 6, 13, 0.9);
  backdrop-filter: blur(18px);
  -webkit-backdrop-filter: blur(18px);
}

.lightbox-shell {
  display: flex;
  flex-direction: column;
  gap: 16px;
  width: min(1180px, 100%);
  max-height: calc(100vh - 56px);
  max-height: calc(100dvh - 56px);
}

.lightbox-bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 20px;
}

.lightbox-title {
  display: flex;
  align-items: baseline;
  gap: 14px;
  min-width: 0;
}

.lightbox-count {
  flex: none;
  color: #82eed9;
  font-size: 13px;
  font-weight: 700;
  font-variant-numeric: tabular-nums;
  letter-spacing: 0.08em;
}

.lightbox-title strong {
  overflow: hidden;
  color: #f2f7ff;
  font-size: 19px;
  font-weight: 650;
  line-height: 1.5;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.lightbox-iconbtn {
  display: grid;
  place-items: center;
  flex: none;
  width: 42px;
  height: 42px;
  padding: 0;
  border: 1px solid rgba(160, 192, 232, 0.2);
  border-radius: 50%;
  color: #e5f1ff;
  background: rgba(14, 27, 44, 0.82);
  cursor: pointer;
  transition: color 0.22s ease, border-color 0.22s ease, background-color 0.22s ease, transform 0.22s ease;
}

.lightbox-iconbtn:hover {
  color: #8df2dd;
  border-color: rgba(126, 240, 209, 0.48);
  background: rgba(18, 42, 58, 0.92);
}

.lightbox-iconbtn:focus-visible {
  outline: 2px solid var(--sb-mint);
  outline-offset: 3px;
}

.lightbox-stage {
  position: relative;
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: 0;
}

.lightbox-image {
  display: block;
  max-width: 100%;
  max-height: calc(100vh - 180px);
  max-height: calc(100dvh - 180px);
  width: auto;
  height: auto;
  object-fit: contain;
  border: 1px solid rgba(150, 184, 228, 0.2);
  border-radius: 16px;
  background: #08111e;
  box-shadow: 0 34px 80px -28px rgba(0, 0, 0, 0.9), 0 0 80px -40px rgba(93, 220, 205, 0.32);
}

.lightbox-nav {
  position: absolute;
  top: 50%;
  z-index: 2;
  width: 46px;
  height: 46px;
  background: rgba(5, 14, 25, 0.8);
  transform: translateY(-50%);
  backdrop-filter: blur(12px);
  -webkit-backdrop-filter: blur(12px);
}

.lightbox-prev {
  left: 14px;
}

.lightbox-next {
  right: 14px;
}

.lightbox-nav:hover {
  transform: translateY(-50%) scale(1.07);
}

.lightbox-desc {
  margin: 0;
  color: #9bafc9;
  font-size: 14.5px;
  line-height: 1.75;
  text-align: center;
}

.lightbox-enter-active,
.lightbox-leave-active {
  transition: opacity 0.24s ease;
}

.lightbox-enter-active .lightbox-shell,
.lightbox-leave-active .lightbox-shell {
  transition: transform 0.28s cubic-bezier(0.2, 0.8, 0.2, 1), opacity 0.24s ease;
}

.lightbox-enter-from,
.lightbox-leave-to {
  opacity: 0;
}

.lightbox-enter-from .lightbox-shell,
.lightbox-leave-to .lightbox-shell {
  opacity: 0;
  transform: translateY(10px) scale(0.985);
}

.lightbox-image-enter-active,
.lightbox-image-leave-active {
  transition: opacity 0.18s ease;
}

.lightbox-image-enter-from,
.lightbox-image-leave-to {
  opacity: 0;
}

@media (hover: none) {
  .gallery-enlarge {
    opacity: 1;
    transform: none;
  }
}

@media (max-width: 900px) {
  .gallery-columns {
    gap: 22px;
  }

  .gallery-column {
    gap: 34px;
  }

  .gallery-media {
    border-radius: 16px;
  }
}

@media (max-width: 720px) {
  .gallery-columns {
    display: flex;
    flex-direction: column;
    gap: 34px;
  }

  .gallery-column {
    display: contents;
  }

  /* Flatten the two desktop columns so the mobile reading order is 01 → 04. */
  .gallery-column:first-child .gallery-card:first-child {
    order: 1;
  }

  .gallery-column:last-child .gallery-card:first-child {
    order: 2;
  }

  .gallery-column:first-child .gallery-card:last-child {
    order: 3;
  }

  .gallery-column:last-child .gallery-card:last-child {
    order: 4;
  }

  .gallery-card h3 {
    margin-top: 18px;
    font-size: 18px;
  }

  .gallery-card figcaption p {
    font-size: 14.5px;
  }

  .gallery-index {
    top: 12px;
    left: 12px;
  }

  .gallery-enlarge {
    right: 12px;
    bottom: 12px;
    padding: 7px 11px;
  }

  .gallery-lightbox {
    padding: 16px;
  }

  .lightbox-shell {
    gap: 12px;
    max-height: calc(100vh - 32px);
    max-height: calc(100dvh - 32px);
  }

  .lightbox-title {
    gap: 10px;
  }

  .lightbox-title strong {
    font-size: 17px;
  }

  .lightbox-image {
    max-height: calc(100vh - 220px);
    max-height: calc(100dvh - 220px);
    border-radius: 12px;
  }

  .lightbox-nav {
    width: 40px;
    height: 40px;
  }

  .lightbox-prev {
    left: 8px;
  }

  .lightbox-next {
    right: 8px;
  }

  .lightbox-desc {
    font-size: 13.5px;
    text-align: left;
  }
}

@media (prefers-reduced-motion: reduce) {
  .gallery-media,
  .gallery-media img,
  .gallery-enlarge,
  .lightbox-enter-active,
  .lightbox-leave-active,
  .lightbox-image-enter-active,
  .lightbox-image-leave-active {
    transition: none;
  }
}
</style>
