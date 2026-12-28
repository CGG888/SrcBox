<script setup lang="ts">
import { computed, ref, watch, onMounted, onBeforeUnmount } from 'vue'
import UiIcon from './UiIcon.vue'
import { getDownloadCopy } from './downloadCopy'
import {
  DOWNLOAD_SOURCES,
  formatBytes,
  resolveDownloadUrl,
  type DownloadSourceDef,
  type DownloadSourceId,
  type ReleaseAsset,
  type ReleaseInfo,
} from './releases'

const props = defineProps<{
  open: boolean
  locale: string
  release: ReleaseInfo | null
  asset: ReleaseAsset | null
  selected: DownloadSourceId
  mode?: 'download' | 'select'
}>()

const emit = defineEmits<{
  (e: 'close'): void
  (e: 'confirm', sourceId: DownloadSourceId): void
}>()

const copy = computed(() => getDownloadCopy(props.locale))
const isSelectOnly = computed(() => props.mode === 'select')
const chosen = ref<DownloadSourceId>(props.selected)

watch(
  () => props.open,
  (open) => {
    if (open) chosen.value = props.selected
  }
)
watch(
  () => props.selected,
  (value) => {
    if (!props.open) chosen.value = value
  }
)

const preview = computed(() => {
  if (!props.release || !props.asset) return null
  return resolveDownloadUrl(props.release, props.asset, chosen.value)
})

const copiedId = ref('')
let copyTimer: number | undefined

function sourceLabel(source: DownloadSourceDef): string {
  return source.id === 'direct' ? copy.value.sourceDirectName : source.label
}
function sourceDesc(source: DownloadSourceDef): string {
  if (source.id === 'direct') return copy.value.sourceDirectDesc
  if (source.id === 'gh-proxy-cn') return copy.value.sourceCnDesc
  return copy.value.sourceProxyDesc
}
function sourceTag(source: DownloadSourceDef): string {
  if (source.id === 'direct') return copy.value.sourceDirectTag
  return source.recommended ? copy.value.sourceRecommendedTag : copy.value.sourceProxyTag
}
function urlFor(source: DownloadSourceDef): string {
  if (!props.release || !props.asset) return ''
  return resolveDownloadUrl(props.release, props.asset, source.id).url
}
function fallbackCopy(value: string) {
  try {
    const area = document.createElement('textarea')
    area.value = value
    area.style.position = 'fixed'
    area.style.opacity = '0'
    document.body.appendChild(area)
    area.select()
    document.execCommand('copy')
    area.remove()
  } catch {
    // Clipboard access may be blocked; the URL stays visible for manual selection.
  }
}
async function copySourceUrl(source: DownloadSourceDef) {
  const url = urlFor(source)
  if (!url) return
  try {
    if (navigator.clipboard?.writeText) await navigator.clipboard.writeText(url)
    else fallbackCopy(url)
  } catch {
    fallbackCopy(url)
  }
  copiedId.value = source.id
  if (typeof window !== 'undefined') {
    if (copyTimer) window.clearTimeout(copyTimer)
    copyTimer = window.setTimeout(() => {
      if (copiedId.value === source.id) copiedId.value = ''
    }, 1800)
  }
}

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Escape' && props.open) emit('close')
}

onMounted(() => window.addEventListener('keydown', onKeydown))
onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown))
</script>

<template>
  <Teleport to="body">
    <Transition name="dl-modal">
      <div
        v-if="open && release && asset"
        class="dl-modal-backdrop"
        role="presentation"
        @click.self="emit('close')"
      >
        <div
          class="dl-modal"
          role="dialog"
          aria-modal="true"
          :aria-label="copy.sourceModalTitle"
        >
          <header class="dl-modal-head">
            <div class="dl-modal-title">
              <span class="dl-modal-icon"><UiIcon name="download" :size="20" /></span>
              <div>
                <h3>{{ copy.sourceModalTitle }}</h3>
                <p>{{ copy.sourceModalSubtitle }}</p>
              </div>
            </div>
            <button class="dl-icon-btn" type="button" :aria-label="copy.close" @click="emit('close')">
              ✕
            </button>
          </header>

          <div v-if="!isSelectOnly" class="dl-modal-target">
            <span class="dl-target-badge">v{{ release.version }}</span>
            <strong class="dl-target-name">{{ asset.name }}</strong>
            <span v-if="formatBytes(asset.size)" class="dl-target-size">{{ formatBytes(asset.size) }}</span>
          </div>

          <p class="dl-source-hint">{{ copy.sourceListHint }}</p>

          <div class="dl-source-options" role="radiogroup" :aria-label="copy.sourceModalTitle">
            <div
              v-for="source in DOWNLOAD_SOURCES"
              :key="source.id"
              class="dl-source-card"
              :class="{ active: chosen === source.id, unavailable: !source.supportsReleaseAssets }"
            >
              <button
                type="button"
                role="radio"
                class="dl-source-pick"
                :aria-checked="chosen === source.id"
                @click="chosen = source.id"
              >
                <span class="dl-radio" aria-hidden="true"></span>
                <span class="dl-source-body">
                  <span class="dl-source-top">
                    <strong>{{ sourceLabel(source) }}</strong>
                    <span class="dl-source-tag" :class="source.recommended ? 'tag-rec' : 'tag-direct'">{{ sourceTag(source) }}</span>
                  </span>
                  <span class="dl-source-desc">{{ sourceDesc(source) }}</span>
                </span>
              </button>
              <button
                type="button"
                class="dl-copy-link"
                :class="{ copied: copiedId === source.id }"
                :title="copiedId === source.id ? copy.linkCopied : copy.copyLink"
                @click="copySourceUrl(source)"
              >
                {{ copiedId === source.id ? copy.linkCopied : copy.copyLink }}
              </button>
            </div>
          </div>

          <div v-if="preview && !isSelectOnly" class="dl-source-preview">
            <span class="dl-preview-label">{{ copy.downloadingVia }}</span>
            <code class="dl-preview-url">{{ preview.url }}</code>
            <p v-if="preview.note" class="dl-preview-note">{{ preview.note }}</p>
          </div>

          <footer class="dl-modal-actions">
            <button type="button" class="dl-btn dl-btn-ghost" @click="emit('close')">{{ copy.cancel }}</button>
            <button type="button" class="dl-btn dl-btn-primary" @click="emit('confirm', chosen)">
              <UiIcon name="download" :size="17" />
              <span>{{ isSelectOnly ? copy.sourceSave : copy.sourceConfirm }}</span>
            </button>
          </footer>
        </div>
      </div>
    </Transition>
  </Teleport>
</template>

<style scoped>
.dl-modal-backdrop {
  position: fixed;
  inset: 0;
  z-index: 1000;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 20px;
  background: rgba(3, 8, 16, 0.72);
  backdrop-filter: blur(6px);
}
.dl-modal {
  width: min(560px, 100%);
  max-height: calc(100vh - 40px);
  overflow: auto;
  padding: 22px;
  border: 1px solid var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  border-radius: 22px;
  background: linear-gradient(155deg, rgba(13, 28, 46, 0.98), rgba(8, 17, 30, 0.99));
  box-shadow: 0 28px 80px rgba(0, 0, 0, 0.55);
  color: var(--vp-c-text-1, #e8f0fb);
}
.dl-modal-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 12px;
}
.dl-modal-title {
  display: flex;
  gap: 12px;
  align-items: flex-start;
}
.dl-modal-icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 38px;
  height: 38px;
  flex: 0 0 auto;
  border-radius: 12px;
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2, #7be6d4);
}
.dl-modal-head h3 {
  margin: 0;
  font-size: 17px;
  font-weight: 750;
  line-height: 1.3;
}
.dl-modal-head p {
  margin: 4px 0 0;
  font-size: 12.5px;
  line-height: 1.55;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-icon-btn {
  flex: 0 0 auto;
  width: 30px;
  height: 30px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 9px;
  background: rgba(255, 255, 255, 0.04);
  color: var(--vp-c-text-2, #a4b7ce);
  cursor: pointer;
}
.dl-icon-btn:hover {
  color: #fff;
  border-color: var(--sb-border-strong, rgba(155, 190, 234, 0.25));
}
.dl-modal-target {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  margin: 16px 0 14px;
  padding: 10px 12px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 12px;
  background: rgba(255, 255, 255, 0.03);
}
.dl-target-badge {
  padding: 2px 8px;
  border-radius: 999px;
  font-size: 11px;
  font-weight: 700;
  color: var(--sb-mint, #82ead6);
  background: rgba(130, 234, 214, 0.12);
}
.dl-target-name {
  font-size: 13px;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  word-break: break-all;
}
.dl-target-size {
  margin-left: auto;
  font-size: 12px;
  color: var(--vp-c-text-3, #7388a2);
}
.dl-source-hint {
  margin: 14px 0 10px;
  font-size: 12px;
  line-height: 1.55;
  color: var(--vp-c-text-3, #7388a2);
}
.dl-source-options {
  display: grid;
  gap: 10px;
}
.dl-source-card {
  display: flex;
  align-items: center;
  gap: 8px;
  width: 100%;
  padding: 10px 12px 10px 13px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 14px;
  background: rgba(255, 255, 255, 0.025);
  color: inherit;
  transition: border-color 0.18s ease, background 0.18s ease, box-shadow 0.18s ease;
}
.dl-source-card:hover {
  border-color: var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  background: rgba(255, 255, 255, 0.045);
}
.dl-source-pick {
  display: flex;
  align-items: flex-start;
  gap: 11px;
  flex: 1 1 auto;
  min-width: 0;
  padding: 2px 0;
  border: 0;
  background: transparent;
  color: inherit;
  text-align: left;
  cursor: pointer;
}
.dl-copy-link {
  flex: 0 0 auto;
  padding: 5px 10px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 999px;
  background: rgba(255, 255, 255, 0.04);
  color: var(--vp-c-text-2, #a4b7ce);
  font-family: inherit;
  font-size: 11.5px;
  font-weight: 700;
  white-space: nowrap;
  cursor: pointer;
  transition: border-color 0.18s ease, color 0.18s ease, background 0.18s ease;
}
.dl-copy-link:hover {
  color: #fff;
  border-color: rgba(130, 234, 214, 0.5);
}
.dl-copy-link.copied {
  color: #04231f;
  background: var(--sb-mint, #82ead6);
  border-color: transparent;
}
.dl-source-card.active {
  border-color: rgba(130, 234, 214, 0.6);
  background: rgba(130, 234, 214, 0.08);
  box-shadow: 0 0 0 1px rgba(130, 234, 214, 0.25) inset;
}
.dl-radio {
  position: relative;
  flex: 0 0 auto;
  width: 17px;
  height: 17px;
  margin-top: 2px;
  border: 1.5px solid var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  border-radius: 50%;
}
.dl-source-card.active .dl-radio {
  border-color: var(--sb-mint, #82ead6);
}
.dl-source-card.active .dl-radio::after {
  content: '';
  position: absolute;
  inset: 3px;
  border-radius: 50%;
  background: var(--sb-mint, #82ead6);
}
.dl-source-body {
  display: grid;
  gap: 4px;
  min-width: 0;
}
.dl-source-top {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 7px;
}
.dl-source-top strong {
  font-size: 13.5px;
  font-weight: 700;
  word-break: break-all;
}
.dl-source-tag {
  padding: 1px 7px;
  border-radius: 999px;
  font-size: 10.5px;
  font-weight: 700;
}
.tag-rec {
  color: #04231f;
  background: var(--sb-mint, #82ead6);
}
.tag-direct {
  color: var(--sb-mint, #82ead6);
  background: rgba(130, 234, 214, 0.12);
}
.dl-source-desc {
  font-size: 12px;
  line-height: 1.55;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-source-warn {
  display: flex;
  gap: 7px;
  align-items: flex-start;
  margin: 11px 0 0;
  padding: 9px 11px;
  border: 1px solid rgba(241, 201, 134, 0.24);
  border-radius: 11px;
  font-size: 12px;
  line-height: 1.55;
  color: #f1c986;
  background: rgba(241, 201, 134, 0.07);
}
.dl-source-preview {
  margin-top: 12px;
  padding: 10px 12px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 12px;
  background: rgba(0, 0, 0, 0.22);
  font-size: 11.5px;
  line-height: 1.5;
}
.dl-preview-label {
  display: block;
  margin-bottom: 4px;
  color: var(--vp-c-text-3, #7388a2);
}
.dl-preview-url {
  display: block;
  overflow-wrap: anywhere;
  color: var(--sb-mint, #82ead6);
  font-family: var(--vp-font-family-mono, Consolas, monospace);
}
.dl-preview-note {
  margin: 6px 0 0;
  color: #f1c986;
}
.dl-modal-actions {
  display: flex;
  justify-content: flex-end;
  gap: 9px;
  margin-top: 18px;
}
.dl-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 7px;
  min-height: 38px;
  padding: 0 16px;
  border-radius: 13px;
  border: 1px solid transparent;
  font-family: inherit;
  font-size: 14px;
  font-weight: 700;
  letter-spacing: 0.012em;
  cursor: pointer;
  transition: transform 0.25s cubic-bezier(0.2, 0.8, 0.2, 1), filter 0.25s ease, border-color 0.25s ease, box-shadow 0.25s ease;
}
.dl-btn:active {
  transform: translateY(1px);
}
.dl-btn-ghost {
  border-color: var(--sb-border, rgba(143, 178, 222, 0.16));
  background: transparent;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-btn-ghost:hover {
  color: #fff;
  border-color: var(--sb-border-strong, rgba(155, 190, 234, 0.25));
}
.dl-btn-primary {
  border-color: rgba(190, 255, 243, 0.52);
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2 0%, #7be6d4 100%);
  box-shadow: 0 12px 30px -10px rgba(97, 224, 203, 0.48), inset 0 1px 0 rgba(255, 255, 255, 0.5);
}
.dl-btn-primary:hover {
  background: linear-gradient(135deg, #b4f9e9 0%, #88eedd 100%);
  transform: translateY(-2px);
}
.dl-modal-enter-active,
.dl-modal-leave-active {
  transition: opacity 0.18s ease;
}
.dl-modal-enter-active .dl-modal,
.dl-modal-leave-active .dl-modal {
  transition: transform 0.18s ease, opacity 0.18s ease;
}
.dl-modal-enter-from,
.dl-modal-leave-to {
  opacity: 0;
}
.dl-modal-enter-from .dl-modal,
.dl-modal-leave-to .dl-modal {
  transform: translateY(8px) scale(0.985);
  opacity: 0;
}
@media (max-width: 520px) {
  .dl-modal {
    padding: 18px;
  }
  .dl-modal-actions {
    flex-direction: column-reverse;
  }
  .dl-btn {
    width: 100%;
  }
}
</style>
