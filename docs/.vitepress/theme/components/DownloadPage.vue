<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import UiIcon from './UiIcon.vue'
import DownloadSourceModal from './DownloadSourceModal.vue'
import { useDownloadFlow } from './useDownloadFlow'
import {
  DOWNLOAD_SOURCES,
  assetSha256,
  formatBytes,
  formatDate,
  formatDateTime,
  renderNotesHtml,
  resolveDownloadUrl,
  sourceDisplayLabel,
  useReleases,
  type DownloadSourceDef,
  type ReleaseAsset,
} from './releases'

const props = withDefaults(defineProps<{ locale?: string }>(), { locale: 'zh' })

const { releases, source, syncing, error, lastSyncedAt, latest, refresh } = useReleases()
const flow = useDownloadFlow(() => props.locale)
const { copy, sourceId, selected, modalOpen, modalMode, pending, feedback, selectSource } = flow

const selectedVersion = ref(latest.value?.version || '')
watch(
  latest,
  (value) => {
    if (value && !selectedVersion.value) selectedVersion.value = value.version
  },
  { immediate: true }
)

const selectedRelease = computed(() => {
  const list = releases.value
  if (!list.length) return null
  return list.find((item) => item.version === selectedVersion.value) || latest.value || list[0]
})

const isLatest = computed(
  () => !!selectedRelease.value && !!latest.value && selectedRelease.value.version === latest.value.version
)
const installerAsset = computed<ReleaseAsset | null>(
  () => selectedRelease.value?.assets.find((asset) => asset.kind === 'installer') || null
)
const portableAsset = computed<ReleaseAsset | null>(
  () => selectedRelease.value?.assets.find((asset) => asset.kind === 'portable') || null
)
const notesHtml = computed(() => renderNotesHtml(selectedRelease.value?.notes || ''))
const verifiableAssets = computed(() =>
  (selectedRelease.value?.assets || []).filter(
    (asset) => (asset.kind === 'installer' || asset.kind === 'portable') && !!asset.sha256
  )
)

const copiedKey = ref('')
let copyTimer: number | undefined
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
    // Clipboard access may be blocked; the hash stays visible for manual selection.
  }
}
async function copySha(key: string, value: string) {
  if (!value) return
  try {
    if (navigator.clipboard?.writeText) await navigator.clipboard.writeText(value)
    else fallbackCopy(value)
  } catch {
    fallbackCopy(value)
  }
  copiedKey.value = key
  if (typeof window !== 'undefined') {
    if (copyTimer) window.clearTimeout(copyTimer)
    copyTimer = window.setTimeout(() => {
      if (copiedKey.value === key) copiedKey.value = ''
    }, 1800)
  }
}

function labelOf(source: DownloadSourceDef): string {
  return sourceDisplayLabel(source, copy.value.sourceDirectName)
}

const copiedSource = ref(false)
let sourceCopyTimer: number | undefined
const currentAsset = computed<ReleaseAsset | null>(() => installerAsset.value || portableAsset.value)
const currentDownloadUrl = computed(() => {
  if (!selectedRelease.value || !currentAsset.value) return ''
  return resolveDownloadUrl(selectedRelease.value, currentAsset.value, sourceId.value).url
})
async function copyCurrentLink() {
  const url = currentDownloadUrl.value
  if (!url) return
  try {
    if (navigator.clipboard?.writeText) await navigator.clipboard.writeText(url)
    else fallbackCopy(url)
  } catch {
    fallbackCopy(url)
  }
  copiedSource.value = true
  if (typeof window !== 'undefined') {
    if (sourceCopyTimer) window.clearTimeout(sourceCopyTimer)
    sourceCopyTimer = window.setTimeout(() => { copiedSource.value = false }, 1800)
  }
}

const titleParts = computed(() => {
  const text = copy.value.pageTitle
  const idx = text.lastIndexOf(' ')
  return idx > 0 ? [text.slice(0, idx), text.slice(idx + 1)] : [text, '']
})

const localePrefix = computed(() => (props.locale === 'zh' ? '' : `/${props.locale}`))
const historyHref = computed(() => `${localePrefix.value}/download/history`)
const githubReleasesHref = 'https://github.com/CGG888/SrcBox/releases'

const syncState = computed(() => {
  if (syncing.value) return 'syncing'
  if (source.value === 'live') return 'live'
  if (source.value === 'cache') return 'cache'
  return 'fallback'
})
</script>

<template>
  <div class="dl-page">
    <!-- Hero: same visual language as the home page hero -->
    <section class="dl-hero">
      <div class="dl-hero-glow" aria-hidden="true"></div>
      <div class="sb-container">
        <div class="dl-hero-copy">
          <p class="sb-eyebrow">
            <span class="sb-eyebrow-dash"></span>
            DOWNLOAD
          </p>
          <h1 class="dl-hero-title">
            <span class="dl-title-line">{{ titleParts[0] }}</span>
            <span v-if="titleParts[1]" class="dl-title-line dl-title-glow">{{ titleParts[1] }}</span>
          </h1>
          <p class="dl-hero-lead">{{ copy.pageLead }}</p>

          <div v-if="selectedRelease" class="dl-hero-meta">
            <span class="dl-meta-chip dl-meta-chip--version">
              <UiIcon name="check" :size="14" />
              v{{ selectedRelease.version }}
            </span>
            <span class="dl-meta-chip">
              <UiIcon name="calendar" :size="14" />
              {{ formatDate(selectedRelease.publishedAt) }}
            </span>
            <span class="dl-meta-chip">
              <UiIcon name="download" :size="14" />
              {{ copy.sourceLabel }}：{{ labelOf(selected) }}
            </span>
          </div>

          <div class="dl-hero-actions">
            <button
              v-if="selectedRelease && installerAsset"
              type="button"
              class="sb-button sb-button--primary"
              @click="flow.requestDownload(selectedRelease, installerAsset)"
            >
              <UiIcon name="download" :size="20" />
              <span>{{ copy.downloadInstaller }} · v{{ selectedRelease.version }}</span>
            </button>
            <a class="sb-button sb-button--secondary" :href="historyHref">
              <span>{{ copy.historyLink }}</span>
              <UiIcon name="arrow-right" :size="18" />
            </a>
          </div>

          <div class="dl-hero-links">
            <a class="sb-text-link" :href="githubReleasesHref" target="_blank" rel="noopener noreferrer">
              <UiIcon name="github" :size="15" />
              <span>GitHub Releases</span>
              <UiIcon name="arrow-up-right" :size="14" />
            </a>
          </div>
        </div>
      </div>
    </section>

    <!-- Main content: same section rhythm as the landing page sections -->
    <section class="sb-section dl-section">
      <div class="sb-container">
        <header class="sb-section-head dl-section-head">
          <div class="sb-heading">
            <p class="sb-eyebrow">
              <span class="sb-eyebrow-dash"></span>
              RELEASES
            </p>
            <h2 class="sb-title">{{ copy.selectVersion }}</h2>
          </div>
          <p class="sb-lead">{{ copy.selectVersionHint }}</p>
        </header>

        <!-- Download source bar -->
        <div class="dl-toolbar">
          <div class="dl-source-bar">
            <span class="dl-toolbar-label">{{ copy.sourceLabel }}</span>
            <code class="dl-source-pill">{{ labelOf(selected) }}</code>
            <button
              type="button"
              class="dl-copy-inline"
              :class="{ copied: copiedSource }"
              :disabled="!currentDownloadUrl"
              @click="copyCurrentLink()"
            >
              {{ copiedSource ? copy.linkCopied : copy.copyLink }}
            </button>
            <button type="button" class="sb-text-link dl-text-btn" @click="flow.openSourcePicker()">
              <span>{{ copy.changeSource }}</span>
              <UiIcon name="arrow-right" :size="14" />
            </button>
          </div>
          <div class="dl-sync-bar" :class="`is-${syncState}`">
            <span class="dl-sync-dot" aria-hidden="true"></span>
            <span v-if="syncState === 'syncing'">{{ copy.syncRefreshing }}</span>
            <span v-else-if="syncState === 'live'">{{ copy.syncLive }}</span>
            <span v-else-if="syncState === 'cache'">{{ copy.syncCache }}</span>
            <span v-else>{{ copy.syncFallback }}</span>
            <button
              type="button"
              class="sb-text-link dl-text-btn"
              :disabled="syncing"
              @click="refresh()"
            >
              <span>{{ syncState === 'fallback' ? copy.retry : copy.refresh }}</span>
            </button>
          </div>
        </div>

        <!-- Quick source switcher: every mirror and direct GitHub stay one click away -->
        <div class="dl-source-chips" role="radiogroup" :aria-label="copy.sourceLabel">
          <button
            v-for="item in DOWNLOAD_SOURCES"
            :key="item.id"
            type="button"
            role="radio"
            class="dl-source-chip"
            :class="{ active: sourceId === item.id, recommended: item.recommended }"
            :aria-checked="sourceId === item.id"
            @click="selectSource(item.id)"
          >
            <span>{{ labelOf(item) }}</span>
            <em v-if="item.recommended">{{ copy.sourceRecommendedTag }}</em>
          </button>
        </div>
        <p class="dl-source-hint">{{ copy.sourceListHint }}</p>

        <!-- Sync fallback / cache banner -->
        <div v-if="syncState === 'fallback' || syncState === 'cache'" class="dl-notice" :class="`is-${syncState}`">
          <UiIcon :name="syncState === 'fallback' ? 'shield' : 'history'" :size="18" />
          <div class="dl-notice-body">
            <strong>{{ syncState === 'fallback' ? copy.fallbackTitle : copy.cacheTitle }}</strong>
            <p>
              {{ syncState === 'fallback' ? copy.syncFallback : copy.syncCache }}
              <template v-if="error">（{{ error }}）</template>
            </p>
            <p v-if="lastSyncedAt" class="dl-notice-time">
              {{ copy.lastSynced }}：{{ formatDateTime(lastSyncedAt) }}
            </p>
          </div>
          <button type="button" class="dl-btn dl-btn-ghost dl-btn-sm" :disabled="syncing" @click="refresh()">
            {{ syncState === 'fallback' ? copy.retry : copy.refresh }}
          </button>
        </div>

        <!-- Feedback after choosing a source / starting a download -->
        <Transition name="dl-fade">
          <div v-if="feedback" class="dl-feedback" role="status">
            <span class="dl-feedback-icon"><UiIcon name="check" :size="15" /></span>
            <div class="dl-feedback-body">
              <strong>{{ feedback.text }}</strong>
              <code v-if="feedback.url" class="dl-feedback-url">{{ feedback.url }}</code>
              <p v-if="feedback.note" class="dl-feedback-note">{{ feedback.note }}</p>
            </div>
          </div>
        </Transition>

        <div v-if="selectedRelease" class="dl-grid">
          <!-- Main download card -->
          <article class="dl-card dl-card--main">
            <div class="dl-card-head">
              <div class="dl-card-heading">
                <div class="dl-badge-row">
                  <span class="dl-badge" :class="isLatest ? 'dl-badge--latest' : 'dl-badge--history'">
                    <UiIcon :name="isLatest ? 'check' : 'history'" :size="13" />
                    {{ isLatest ? copy.latestBadge : copy.historyBadge }}
                  </span>
                  <span v-if="selectedRelease.prerelease" class="dl-badge dl-badge--pre">
                    {{ copy.prereleaseBadge }}
                  </span>
                </div>
                <h3>{{ selectedRelease.title }}</h3>
                <p class="dl-card-sub">
                  {{ copy.publishedLabel }}：{{ formatDate(selectedRelease.publishedAt) }}
                </p>
              </div>
            </div>

            <div class="dl-version-row">
              <label class="dl-select-label" for="dl-version-select">{{ copy.selectVersion }}</label>
              <div class="dl-select-wrap">
                <select id="dl-version-select" v-model="selectedVersion" class="dl-select">
                  <option v-for="item in releases" :key="item.version" :value="item.version">
                    v{{ item.version }}{{ item.version === latest?.version ? `（${copy.latestBadge}）` : '' }}{{ item.prerelease ? `（${copy.prereleaseBadge}）` : '' }}
                  </option>
                </select>
              </div>
              <p class="dl-select-hint">{{ copy.selectVersionHint }}</p>
            </div>

            <div class="dl-assets">
              <div v-if="installerAsset" class="dl-asset dl-asset--primary">
                <div class="dl-asset-icon"><UiIcon name="download" :size="22" /></div>
                <div class="dl-asset-copy">
                  <strong>{{ copy.installerTitle }}</strong>
                  <span>{{ copy.installerDesc }}</span>
                  <small v-if="formatBytes(installerAsset.size)">{{ installerAsset.name }} · {{ formatBytes(installerAsset.size) }}</small>
                </div>
                <button type="button" class="dl-btn dl-btn-primary" @click="flow.requestDownload(selectedRelease, installerAsset)">
                  <UiIcon name="download" :size="16" />
                  <span>{{ copy.downloadInstaller }}</span>
                </button>
              </div>

              <div v-if="portableAsset" class="dl-asset">
                <div class="dl-asset-icon"><UiIcon name="grid" :size="22" /></div>
                <div class="dl-asset-copy">
                  <strong>{{ copy.portableTitle }}</strong>
                  <span>{{ copy.portableDesc }}</span>
                  <small v-if="formatBytes(portableAsset.size)">{{ portableAsset.name }} · {{ formatBytes(portableAsset.size) }}</small>
                </div>
                <button type="button" class="dl-btn dl-btn-ghost" @click="flow.requestDownload(selectedRelease, portableAsset)">
                  <UiIcon name="download" :size="16" />
                  <span>{{ copy.downloadPortable }}</span>
                </button>
              </div>

              <p v-else class="dl-asset-missing">{{ copy.portableMissing }} · {{ copy.noteNoPortableForOld }}</p>
            </div>

            <div class="dl-verify">
              <div class="dl-verify-head">
                <UiIcon name="shield" :size="18" />
                <strong>{{ copy.checksumTitle }}</strong>
                <span class="dl-verify-version">v{{ selectedRelease.version }}</span>
              </div>
              <p class="dl-verify-hint">{{ copy.checksumHint }}</p>
              <div v-if="verifiableAssets.length" class="dl-verify-list">
                <div v-for="asset in verifiableAssets" :key="asset.name" class="dl-verify-row">
                  <span class="dl-verify-file">{{ asset.name }}</span>
                  <code class="dl-verify-hash">{{ assetSha256(asset) }}</code>
                  <button
                    type="button"
                    class="dl-copy-btn"
                    :class="{ copied: copiedKey === asset.name }"
                    @click="copySha(asset.name, assetSha256(asset))"
                  >
                    {{ copiedKey === asset.name ? copy.copied : copy.copyChecksum }}
                  </button>
                </div>
              </div>
              <p v-else class="dl-verify-missing">{{ copy.checksumMissing }}</p>
            </div>

            <div class="dl-card-links">
              <a class="sb-text-link" :href="selectedRelease.htmlUrl" target="_blank" rel="noopener noreferrer">
                <UiIcon name="github" :size="15" />
                <span>{{ copy.openRelease }}</span>
              </a>
              <a class="sb-text-link" :href="historyHref">
                <span>{{ copy.viewAllHistory }}</span>
                <UiIcon name="arrow-right" :size="15" />
              </a>
            </div>
          </article>

          <!-- Release notes card -->
          <aside class="dl-card dl-card--notes">
            <header class="dl-notes-head">
              <h3>
                <UiIcon name="book" :size="19" />
                <span>{{ copy.notesLabel }}</span>
              </h3>
            </header>
            <div
              v-if="notesHtml"
              class="dl-notes-scroll"
              tabindex="0"
              role="region"
              :aria-label="copy.notesLabel"
            >
              <div class="dl-notes" v-html="notesHtml"></div>
            </div>
            <p v-else class="dl-notes-empty">—</p>
          </aside>
        </div>

        <!-- History entry card -->
        <a class="dl-history-entry" :href="historyHref">
          <span class="dl-history-icon"><UiIcon name="history" :size="24" /></span>
          <span class="dl-history-copy">
            <strong>{{ copy.historyLink }}</strong>
            <small>{{ copy.historyCount(releases.length) }} · {{ copy.historyLead }}</small>
          </span>
          <UiIcon name="arrow-right" :size="18" />
        </a>

        <p class="dl-data-note">
          {{ copy.dataNote }}<br />
          {{ copy.lastSynced }}：{{ lastSyncedAt ? formatDateTime(lastSyncedAt) : '—' }}
        </p>
      </div>
    </section>

    <DownloadSourceModal
      :open="modalOpen"
      :locale="locale"
      :release="pending?.release || selectedRelease"
      :asset="pending?.asset || installerAsset"
      :selected="sourceId"
      :mode="modalMode"
      @close="flow.closeModal()"
      @confirm="flow.confirmSource"
    />
  </div>
</template>

<style scoped>
.dl-page {
  position: relative;
}

/* Hero mirrors HomeHero: radial glows, dotted grid mask, large display title */
.dl-hero {
  position: relative;
  isolation: isolate;
  overflow: hidden;
  padding: 90px 0 40px;
  background:
    radial-gradient(ellipse 46% 58% at 82% 32%, rgba(45, 212, 191, 0.13), transparent 68%),
    radial-gradient(ellipse 36% 60% at 100% 56%, rgba(99, 102, 241, 0.16), transparent 72%),
    radial-gradient(ellipse 36% 50% at 4% 6%, rgba(56, 189, 248, 0.08), transparent 74%),
    linear-gradient(180deg, #050a14 0%, #060c18 58%, #050a13 100%);
}

.dl-hero-glow {
  position: absolute;
  inset: 0;
  z-index: -1;
  pointer-events: none;
  background-image: radial-gradient(rgba(148, 190, 255, 0.06) 1px, transparent 1px);
  background-size: 38px 38px;
  mask-image: linear-gradient(180deg, rgba(0, 0, 0, 0.5), transparent 72%);
  -webkit-mask-image: linear-gradient(180deg, rgba(0, 0, 0, 0.5), transparent 72%);
}

.dl-hero-copy {
  max-width: 860px;
}

.dl-hero-title {
  margin: 0;
  color: #f3f7ff;
  font-size: clamp(44px, 4.9vw, 68px);
  font-weight: 800;
  line-height: 1.14;
  letter-spacing: -0.035em;
  text-wrap: balance;
}

.dl-title-line {
  display: block;
}

.dl-title-glow {
  width: fit-content;
  padding-bottom: 0.06em;
  color: #8cebd9;
  background: var(--sb-title-gradient, linear-gradient(100deg, #8ff3d9 0%, #70dff1 37%, #8fc1ff 72%, #b6abff 100%));
  -webkit-background-clip: text;
  background-clip: text;
  -webkit-text-fill-color: transparent;
}

@supports not ((-webkit-background-clip: text) or (background-clip: text)) {
  .dl-title-glow {
    color: #8cebd9;
    -webkit-text-fill-color: currentColor;
  }
}

.dl-hero-lead {
  margin: 24px 0 0;
  max-width: 680px;
  color: #a7b8cf;
  font-size: 17px;
  line-height: 1.85;
  letter-spacing: 0.005em;
}

.dl-hero-meta {
  display: flex;
  flex-wrap: wrap;
  gap: 9px;
  margin-top: 24px;
}

.dl-meta-chip {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  min-height: 29px;
  padding: 4px 11px;
  border: 1px solid rgba(155, 183, 220, 0.14);
  border-radius: 999px;
  color: #9db3cd;
  background: rgba(147, 172, 205, 0.055);
  font-size: 13px;
  font-weight: 500;
  line-height: 1.45;
  letter-spacing: 0.015em;
}

.dl-meta-chip--version {
  border-color: rgba(130, 234, 214, 0.32);
  color: #8cebd9;
  background: rgba(130, 234, 214, 0.09);
}

.dl-hero-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 14px;
  margin-top: 32px;
}

.dl-hero-links {
  margin-top: 22px;
}

.dl-section {
  padding-top: 56px;
}

.dl-section-head {
  margin-bottom: 34px;
}

/* Toolbar */
.dl-toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 10px 18px;
  margin-bottom: 18px;
  padding: 14px 18px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 18px;
  background: linear-gradient(155deg, rgba(13, 28, 46, 0.62), rgba(8, 17, 30, 0.72));
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.035);
}

.dl-source-bar,
.dl-sync-bar {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 9px;
  font-size: 13px;
  color: #9eb1c8;
}

.dl-toolbar-label {
  color: #8298b3;
}

.dl-source-pill {
  padding: 4px 10px;
  border-radius: 9px;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 12px;
  color: #8cebd9;
  background: rgba(130, 234, 214, 0.09);
  border: 1px solid rgba(130, 234, 214, 0.24);
}

.dl-text-btn {
  padding: 0;
  border: none;
  background: none;
  font: inherit;
  cursor: pointer;
}

.dl-copy-inline {
  padding: 4px 10px;
  border: 1px solid rgba(130, 234, 214, 0.3);
  border-radius: 999px;
  background: rgba(130, 234, 214, 0.08);
  color: #8cebd9;
  font: inherit;
  font-size: 12px;
  font-weight: 700;
  cursor: pointer;
  transition: background 0.18s ease, color 0.18s ease, border-color 0.18s ease;
}

.dl-copy-inline:hover:not(:disabled) {
  border-color: rgba(130, 234, 214, 0.55);
  background: rgba(130, 234, 214, 0.14);
}

.dl-copy-inline.copied {
  color: #04231f;
  background: #82ead6;
  border-color: transparent;
}

.dl-copy-inline:disabled {
  opacity: 0.5;
  cursor: default;
}

.dl-source-chips {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin: 0 0 8px;
}

.dl-source-chip {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 6px 12px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 999px;
  background: rgba(255, 255, 255, 0.03);
  color: #9eb1c8;
  font: inherit;
  font-size: 12.5px;
  font-weight: 600;
  cursor: pointer;
  transition: border-color 0.18s ease, color 0.18s ease, background 0.18s ease;
}

.dl-source-chip:hover {
  color: #fff;
  border-color: var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  background: rgba(255, 255, 255, 0.06);
}

.dl-source-chip.active {
  color: #04231f;
  border-color: transparent;
  background: linear-gradient(135deg, #a8f5e2, #7be6d4);
}

.dl-source-chip em {
  padding: 1px 6px;
  border-radius: 999px;
  background: rgba(130, 234, 214, 0.16);
  color: #8cebd9;
  font-size: 10.5px;
  font-style: normal;
  font-weight: 700;
}

.dl-source-chip.active em {
  background: rgba(4, 35, 31, 0.16);
  color: #04231f;
}

.dl-source-hint {
  margin: 0 0 18px;
  font-size: 12.5px;
  line-height: 1.55;
  color: #7388a2;
}

.dl-text-btn:disabled {
  opacity: 0.55;
  cursor: default;
}

.dl-sync-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: #82ead6;
  box-shadow: 0 0 0 3px rgba(130, 234, 214, 0.12);
}

.dl-sync-bar.is-cache .dl-sync-dot {
  background: #f1c986;
  box-shadow: 0 0 0 3px rgba(241, 201, 134, 0.14);
}

.dl-sync-bar.is-fallback .dl-sync-dot {
  background: #ff9cb3;
  box-shadow: 0 0 0 3px rgba(255, 156, 179, 0.14);
}

.dl-sync-bar.is-syncing .dl-sync-dot {
  animation: dl-pulse 1.1s ease-in-out infinite;
}

@keyframes dl-pulse {
  0%, 100% { opacity: 0.35; }
  50% { opacity: 1; }
}

.dl-notice {
  display: flex;
  align-items: flex-start;
  gap: 11px;
  margin-bottom: 18px;
  padding: 14px 16px;
  border-radius: 16px;
  border: 1px solid rgba(241, 201, 134, 0.28);
  background: rgba(241, 201, 134, 0.07);
  color: #f1c986;
  font-size: 13px;
  line-height: 1.6;
}

.dl-notice.is-cache {
  border-color: rgba(120, 209, 245, 0.25);
  background: rgba(120, 209, 245, 0.07);
  color: #78d1f5;
}

.dl-notice-body {
  flex: 1;
  min-width: 0;
}

.dl-notice-body strong {
  display: block;
  font-size: 13.5px;
}

.dl-notice-body p {
  margin: 3px 0 0;
  color: #9eb1c8;
}

.dl-notice-time {
  font-size: 12px;
  color: #8298b3 !important;
}

.dl-feedback {
  display: flex;
  align-items: flex-start;
  gap: 11px;
  margin-bottom: 18px;
  padding: 13px 16px;
  border: 1px solid rgba(130, 234, 214, 0.34);
  border-radius: 16px;
  background: rgba(130, 234, 214, 0.08);
}

.dl-feedback-icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: 0 0 auto;
  width: 26px;
  height: 26px;
  border-radius: 50%;
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2, #7be6d4);
}

.dl-feedback-body {
  min-width: 0;
  display: grid;
  gap: 4px;
}

.dl-feedback-body strong {
  font-size: 13.5px;
  color: #eef4ff;
}

.dl-feedback-url {
  display: block;
  overflow-wrap: anywhere;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 11.5px;
  color: #8cebd9;
}

.dl-feedback-note {
  margin: 0;
  font-size: 12.5px;
  color: #f1c986;
}

/* Cards follow the landing page feature-card surface */
.dl-grid {
  display: grid;
  grid-template-columns: minmax(0, 1.35fr) minmax(0, 1fr);
  gap: 20px;
  align-items: stretch;
}

.dl-card {
  --accent-rgb: 126, 239, 213;
  position: relative;
  isolation: isolate;
  min-width: 0;
  padding: 30px 28px 28px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 22px;
  background:
    radial-gradient(ellipse 85% 65% at 0% 0%, rgba(var(--accent-rgb), 0.075), transparent 66%),
    linear-gradient(155deg, rgba(13, 28, 46, 0.82), rgba(8, 17, 30, 0.92));
  box-shadow:
    0 26px 50px -36px rgba(0, 0, 0, 0.85),
    inset 0 1px 0 rgba(255, 255, 255, 0.035);
}

.dl-card::after {
  content: '';
  position: absolute;
  top: 0;
  left: 28px;
  width: 52px;
  height: 1px;
  background: linear-gradient(90deg, rgba(var(--accent-rgb), 0.85), transparent);
  opacity: 0.55;
}

.dl-card--notes {
  --accent-rgb: 124, 203, 255;
  display: flex;
  flex-direction: column;
  /* Let the main card determine the row height; the notes card stretches to match it
     and scrolls internally instead of expanding the row. */
  height: 0;
  min-height: 100%;
  overflow: hidden;
  padding: 26px 22px 24px 26px;
}

.dl-badge-row {
  display: flex;
  flex-wrap: wrap;
  gap: 7px;
}

.dl-badge {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 4px 10px;
  border-radius: 999px;
  font-size: 12px;
  font-weight: 650;
  letter-spacing: 0.015em;
}

.dl-badge--latest {
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2, #7be6d4);
}

.dl-badge--history {
  color: #9db3cd;
  background: rgba(147, 172, 205, 0.08);
  border: 1px solid rgba(155, 183, 220, 0.14);
}

.dl-badge--pre {
  color: #f1c986;
  background: rgba(241, 201, 134, 0.12);
}

.dl-card-heading h3 {
  margin: 18px 0 0;
  color: #eef4ff;
  font-size: 22px;
  font-weight: 700;
  line-height: 1.4;
  letter-spacing: -0.01em;
}

.dl-card-sub {
  margin: 7px 0 0;
  font-size: 13px;
  color: #8fa4be;
}

.dl-version-row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 10px 14px;
  margin: 22px 0 18px;
  padding: 14px 16px;
  border: 1px solid rgba(155, 183, 220, 0.12);
  border-radius: 16px;
  background: rgba(147, 172, 205, 0.055);
}

.dl-select-label {
  font-size: 13px;
  font-weight: 600;
  color: #9db3cd;
}

.dl-select-wrap {
  position: relative;
}

.dl-select {
  height: 38px;
  padding: 0 32px 0 13px;
  border-radius: 10px;
  border: 1px solid var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  background: #0a1524;
  color: #e8f0fb;
  font-family: inherit;
  font-size: 13.5px;
  font-weight: 600;
  cursor: pointer;
}

.dl-select:focus {
  outline: 2px solid rgba(130, 234, 214, 0.5);
  outline-offset: 1px;
}

.dl-select-hint {
  margin: 0;
  flex: 1 1 200px;
  font-size: 12.5px;
  line-height: 1.6;
  color: #8298b3;
}

.dl-assets {
  display: grid;
  gap: 12px;
}

.dl-asset {
  display: flex;
  align-items: center;
  gap: 15px;
  flex-wrap: wrap;
  padding: 17px 18px;
  border: 1px solid rgba(155, 183, 220, 0.12);
  border-radius: 18px;
  background: rgba(8, 17, 30, 0.5);
}

.dl-asset--primary {
  border-color: rgba(130, 234, 214, 0.26);
  background:
    radial-gradient(ellipse 70% 90% at 0% 0%, rgba(126, 239, 213, 0.08), transparent 70%),
    rgba(8, 17, 30, 0.5);
}

.dl-asset-icon {
  display: grid;
  place-items: center;
  flex: 0 0 auto;
  width: 50px;
  height: 50px;
  border: 1px solid rgba(126, 239, 213, 0.18);
  border-radius: 14px;
  color: #7eefd5;
  background: rgba(126, 239, 213, 0.09);
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.07);
}

.dl-asset-copy {
  flex: 1 1 210px;
  min-width: 0;
  display: grid;
  gap: 4px;
}

.dl-asset-copy strong {
  color: #eef4ff;
  font-size: 16px;
  font-weight: 700;
  line-height: 1.45;
}

.dl-asset-copy span {
  color: #9eb1c8;
  font-size: 13.5px;
  line-height: 1.75;
}

.dl-asset-copy small {
  font-size: 12px;
  color: #8298b3;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  word-break: break-all;
}

.dl-asset-missing {
  margin: 0;
  font-size: 13px;
  color: #8298b3;
}

.dl-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  min-height: 46px;
  padding: 0 20px;
  border-radius: 13px;
  border: 1px solid transparent;
  font-family: inherit;
  font-size: 14.5px;
  font-weight: 700;
  line-height: 1.2;
  letter-spacing: 0.012em;
  white-space: nowrap;
  cursor: pointer;
  transition: transform 0.25s cubic-bezier(0.2, 0.8, 0.2, 1), box-shadow 0.25s ease,
    border-color 0.25s ease, background-color 0.25s ease, color 0.25s ease, filter 0.25s ease;
}

.dl-btn:active {
  transform: translateY(0);
}

.dl-btn-sm {
  min-height: 36px;
  padding: 0 14px;
  font-size: 13px;
}

.dl-btn-primary {
  border-color: rgba(190, 255, 243, 0.52);
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2 0%, #7be6d4 100%);
  box-shadow: 0 12px 30px -10px rgba(97, 224, 203, 0.48), inset 0 1px 0 rgba(255, 255, 255, 0.5);
}

.dl-btn-primary:hover {
  background: linear-gradient(135deg, #b4f9e9 0%, #88eedd 100%);
  box-shadow: 0 17px 36px -11px rgba(97, 224, 203, 0.6), inset 0 1px 0 rgba(255, 255, 255, 0.55);
  transform: translateY(-2px);
}

.dl-btn-ghost {
  border-color: rgba(155, 187, 229, 0.2);
  color: #e9f2ff;
  background: rgba(14, 27, 46, 0.64);
  box-shadow: 0 10px 24px -18px rgba(0, 0, 0, 0.8), inset 0 1px 0 rgba(255, 255, 255, 0.055);
}

.dl-btn-ghost:hover {
  border-color: rgba(126, 240, 209, 0.42);
  color: #f5fffd;
  background: rgba(19, 38, 61, 0.88);
  transform: translateY(-2px);
}

.dl-verify {
  margin-top: 18px;
  padding: 16px 18px;
  border: 1px solid rgba(130, 234, 214, 0.22);
  border-radius: 18px;
  background:
    radial-gradient(ellipse 70% 90% at 100% 0%, rgba(126, 239, 213, 0.07), transparent 70%),
    rgba(8, 17, 30, 0.5);
}

.dl-verify-head {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  color: #eef4ff;
  font-size: 15px;
}

.dl-verify-head :deep(.ui-icon) {
  color: #7eefd5;
}

.dl-verify-head strong {
  font-weight: 700;
}

.dl-verify-version {
  padding: 2px 9px;
  border-radius: 999px;
  color: #8cebd9;
  background: rgba(130, 234, 214, 0.1);
  border: 1px solid rgba(130, 234, 214, 0.24);
  font-size: 12px;
  font-weight: 650;
}

.dl-verify-hint {
  margin: 8px 0 0;
  color: #8298b3;
  font-size: 12.5px;
  line-height: 1.7;
}

.dl-verify-list {
  display: grid;
  gap: 10px;
  margin-top: 12px;
}

.dl-verify-row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px 10px;
  padding: 10px 12px;
  border: 1px solid rgba(155, 183, 220, 0.12);
  border-radius: 12px;
  background: rgba(0, 0, 0, 0.18);
}

.dl-verify-file {
  flex: 0 0 auto;
  color: #eef4ff;
  font-size: 12.5px;
  font-weight: 600;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  word-break: break-all;
}

.dl-verify-hash {
  flex: 1 1 260px;
  min-width: 0;
  color: #8cebd9;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 12px;
  line-height: 1.6;
  overflow-wrap: anywhere;
}

.dl-copy-btn {
  flex: 0 0 auto;
  min-height: 30px;
  padding: 0 12px;
  border: 1px solid rgba(155, 187, 229, 0.22);
  border-radius: 9px;
  background: rgba(14, 27, 46, 0.7);
  color: #e9f2ff;
  font-family: inherit;
  font-size: 12px;
  font-weight: 650;
  cursor: pointer;
  transition: border-color 0.2s ease, background-color 0.2s ease, color 0.2s ease;
}

.dl-copy-btn:hover {
  border-color: rgba(126, 240, 209, 0.45);
  background: rgba(19, 38, 61, 0.9);
}

.dl-copy-btn.copied {
  border-color: rgba(130, 234, 214, 0.5);
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2, #7be6d4);
}

.dl-verify-missing {
  margin: 10px 0 0;
  color: #8298b3;
  font-size: 12.5px;
}

.dl-card-links {
  display: flex;
  flex-wrap: wrap;
  gap: 22px;
  margin-top: 20px;
}

.dl-notes-head {
  flex: 0 0 auto;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  margin-bottom: 12px;
  padding-bottom: 12px;
  border-bottom: 1px solid rgba(155, 183, 220, 0.12);
}

.dl-notes-head h3 {
  display: inline-flex;
  align-items: center;
  gap: 9px;
  margin: 0;
  color: #eef4ff;
  font-size: 18px;
  font-weight: 700;
  letter-spacing: -0.01em;
}

.dl-notes-head h3 :deep(.ui-icon) {
  color: #7ccbff;
}

.dl-notes-scroll {
  flex: 1 1 auto;
  min-height: 0;
  overflow-y: auto;
  overscroll-behavior: contain;
  padding: 12px 14px;
  border: 1px solid rgba(155, 183, 220, 0.12);
  border-radius: 14px;
  background: rgba(8, 17, 30, 0.45);
  scrollbar-width: thin;
  scrollbar-color: rgba(130, 234, 214, 0.35) transparent;
}

.dl-notes-scroll:focus-visible {
  outline: 2px solid rgba(130, 234, 214, 0.5);
  outline-offset: 2px;
}

.dl-notes-scroll::-webkit-scrollbar {
  width: 8px;
}

.dl-notes-scroll::-webkit-scrollbar-track {
  background: transparent;
}

.dl-notes-scroll::-webkit-scrollbar-thumb {
  border: 2px solid transparent;
  border-radius: 999px;
  background-color: rgba(130, 234, 214, 0.32);
  background-clip: content-box;
}

.dl-notes-scroll::-webkit-scrollbar-thumb:hover {
  background-color: rgba(130, 234, 214, 0.5);
}

.dl-notes {
  position: relative;
  font-size: 14px;
  line-height: 1.85;
  color: #9eb1c8;
}

.dl-notes :deep(h2),
.dl-notes :deep(h3),
.dl-notes :deep(h4),
.dl-notes :deep(h5) {
  margin: 16px 0 6px;
  color: #eef4ff;
  font-size: 15px;
  font-weight: 700;
}

.dl-notes :deep(p) {
  margin: 7px 0;
}

.dl-notes :deep(ul) {
  margin: 7px 0;
  padding-left: 20px;
}

.dl-notes :deep(li) {
  margin: 4px 0;
}

.dl-notes :deep(code) {
  padding: 1px 6px;
  border-radius: 6px;
  font-size: 12.5px;
  background: rgba(255, 255, 255, 0.06);
  color: #8cebd9;
}

.dl-notes :deep(a) {
  color: #8cebd9;
}

.dl-notes :deep(hr) {
  margin: 12px 0;
  border: none;
  border-top: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
}

.dl-notes :deep(blockquote) {
  margin: 7px 0;
  padding-left: 12px;
  border-left: 2px solid var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  color: #8298b3;
}

.dl-notes-empty {
  margin: 0;
  color: #8298b3;
}

.dl-history-entry {
  display: flex;
  align-items: center;
  gap: 16px;
  margin-top: 20px;
  padding: 22px 26px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 22px;
  background:
    radial-gradient(ellipse 60% 80% at 100% 0%, rgba(180, 167, 255, 0.08), transparent 70%),
    linear-gradient(155deg, rgba(13, 28, 46, 0.82), rgba(8, 17, 30, 0.92));
  box-shadow:
    0 26px 50px -36px rgba(0, 0, 0, 0.85),
    inset 0 1px 0 rgba(255, 255, 255, 0.035);
  color: #eef4ff;
  text-decoration: none !important;
  transition: transform 0.35s cubic-bezier(0.2, 0.8, 0.2, 1), border-color 0.35s ease, box-shadow 0.35s ease;
}

.dl-history-entry:hover {
  transform: translateY(-3px);
  border-color: rgba(180, 167, 255, 0.32);
  box-shadow:
    0 34px 58px -36px rgba(0, 0, 0, 0.92),
    0 0 44px -22px rgba(180, 167, 255, 0.4),
    inset 0 1px 0 rgba(255, 255, 255, 0.055);
}

.dl-history-icon {
  display: grid;
  place-items: center;
  flex: 0 0 auto;
  width: 50px;
  height: 50px;
  border: 1px solid rgba(180, 167, 255, 0.2);
  border-radius: 14px;
  color: #b4a7ff;
  background: rgba(180, 167, 255, 0.09);
}

.dl-history-copy {
  flex: 1;
  min-width: 0;
  display: grid;
  gap: 4px;
}

.dl-history-copy strong {
  font-size: 16px;
  font-weight: 700;
}

.dl-history-copy small {
  font-size: 13.5px;
  line-height: 1.7;
  color: #9eb1c8;
}

.dl-history-entry > :deep(.ui-icon) {
  color: #8298b3;
}

.dl-data-note {
  margin: 26px 0 0;
  font-size: 12.5px;
  line-height: 1.75;
  color: #8298b3;
}

.dl-fade-enter-active,
.dl-fade-leave-active {
  transition: opacity 0.18s ease;
}

.dl-fade-enter-from,
.dl-fade-leave-to {
  opacity: 0;
}

@media (max-width: 960px) {
  .dl-hero {
    padding-top: 68px;
  }
  .dl-grid {
    grid-template-columns: 1fr;
  }
  .dl-card--notes {
    height: auto;
    min-height: 0;
  }
  .dl-notes-scroll {
    max-height: min(420px, 60vh);
  }
  .dl-section {
    padding-top: 40px;
  }
}

@media (max-width: 640px) {
  .dl-hero {
    padding: 52px 0 28px;
  }
  .dl-hero-title {
    font-size: clamp(34px, 9.5vw, 46px);
  }
  .dl-hero-lead {
    margin-top: 18px;
    font-size: 15px;
    line-height: 1.8;
  }
  .dl-hero-actions {
    margin-top: 26px;
    gap: 10px;
  }
  .dl-hero-actions .sb-button {
    width: 100%;
  }
  .dl-section {
    padding-top: 28px;
  }
  .dl-card {
    padding: 24px 20px 22px;
    border-radius: 19px;
  }
  .dl-card--notes {
    padding: 22px 20px;
  }
  .dl-asset {
    padding: 15px;
  }
  .dl-asset .dl-btn {
    width: 100%;
  }
  .dl-toolbar {
    align-items: flex-start;
    flex-direction: column;
  }
  .dl-history-entry {
    padding: 18px;
  }
}
</style>
