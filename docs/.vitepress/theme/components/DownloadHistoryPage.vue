<script setup lang="ts">
import { computed, reactive, ref } from 'vue'
import UiIcon from './UiIcon.vue'
import DownloadSourceModal from './DownloadSourceModal.vue'
import { useDownloadFlow } from './useDownloadFlow'
import {
  assetSha256,
  formatBytes,
  formatDate,
  formatDateTime,
  renderNotesHtml,
  sourceDisplayLabel,
  useReleases,
  type DownloadSourceDef,
  type ReleaseAsset,
  type ReleaseInfo,
} from './releases'

const props = withDefaults(defineProps<{ locale?: string }>(), { locale: 'zh' })

const { releases, source, syncing, error, lastSyncedAt, latest, refresh } = useReleases()
const flow = useDownloadFlow(() => props.locale)
const { copy, sourceId, selected, modalOpen, modalMode, pending, feedback } = flow

function labelOf(source: DownloadSourceDef): string {
  return sourceDisplayLabel(source, copy.value.sourceDirectName)
}

const expanded = reactive<Record<string, boolean>>({})
function toggleNotes(version: string) {
  expanded[version] = !expanded[version]
}

const titleParts = computed(() => {
  const text = copy.value.historyTitle
  const idx = text.lastIndexOf(' ')
  if (idx > 0) return [text.slice(0, idx), text.slice(idx + 1)]
  if (text.length > 4) return [text.slice(0, text.length - 2), text.slice(text.length - 2)]
  return [text, '']
})

const localePrefix = computed(() => (props.locale === 'zh' ? '' : `/${props.locale}`))
const downloadHref = computed(() => `${localePrefix.value}/download/`)

const syncState = computed(() => {
  if (syncing.value) return 'syncing'
  if (source.value === 'live') return 'live'
  if (source.value === 'cache') return 'cache'
  return 'fallback'
})

function isLatest(release: ReleaseInfo): boolean {
  return !!latest.value && release.version === latest.value.version
}

function installerOf(release: ReleaseInfo) {
  return release.assets.find((asset) => asset.kind === 'installer') || null
}
function portableOf(release: ReleaseInfo) {
  return release.assets.find((asset) => asset.kind === 'portable') || null
}
function verifiableAssetsOf(release: ReleaseInfo): ReleaseAsset[] {
  return release.assets.filter(
    (asset) => (asset.kind === 'installer' || asset.kind === 'portable') && !!asset.sha256
  )
}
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
</script>

<template>
  <div class="dlh-page">
    <!-- Hero: same visual language as the home page hero -->
    <section class="dlh-hero">
      <div class="dlh-hero-glow" aria-hidden="true"></div>
      <div class="sb-container">
        <div class="dlh-hero-copy">
          <p class="sb-eyebrow">
            <span class="sb-eyebrow-dash"></span>
            VERSION HISTORY
          </p>
          <h1 class="dlh-hero-title">
            <span class="dlh-title-line">{{ titleParts[0] }}</span>
            <span v-if="titleParts[1]" class="dlh-title-line dlh-title-glow">{{ titleParts[1] }}</span>
          </h1>
          <p class="dlh-hero-lead">{{ copy.historyLead }}</p>

          <div class="dlh-hero-meta">
            <span class="dlh-meta-chip dlh-meta-chip--version">
              <UiIcon name="history" :size="14" />
              {{ copy.historyCount(releases.length) }}
            </span>
            <span class="dlh-meta-chip">
              <UiIcon name="download" :size="14" />
              {{ copy.sourceLabel }}：{{ labelOf(selected) }}
            </span>
          </div>

          <div class="dlh-hero-actions">
            <a class="sb-button sb-button--secondary" :href="downloadHref">
              <UiIcon name="arrow-right" :size="18" class="dlh-back-icon" />
              <span>{{ copy.backToDownload }}</span>
            </a>
          </div>
        </div>
      </div>
    </section>

    <section class="sb-section dlh-section">
      <div class="sb-container">
        <header class="sb-section-head dlh-section-head">
          <div class="sb-heading">
            <p class="sb-eyebrow">
              <span class="sb-eyebrow-dash"></span>
              ALL RELEASES
            </p>
            <h2 class="sb-title">{{ copy.versionsListTitle }}</h2>
          </div>
          <p class="sb-lead">{{ copy.historyListHint }}</p>
        </header>

        <div class="dlh-toolbar">
          <div class="dlh-source-bar">
            <span class="dlh-toolbar-label">{{ copy.sourceLabel }}</span>
            <code class="dlh-source-pill">{{ labelOf(selected) }}</code>
            <button type="button" class="sb-text-link dlh-text-btn" @click="flow.openSourcePicker()">
              <span>{{ copy.changeSource }}</span>
              <UiIcon name="arrow-right" :size="14" />
            </button>
          </div>
          <div class="dlh-sync-bar" :class="`is-${syncState}`">
            <span class="dlh-dot" aria-hidden="true"></span>
            <span v-if="syncState === 'syncing'">{{ copy.syncRefreshing }}</span>
            <span v-else-if="syncState === 'live'">{{ copy.syncLive }}</span>
            <span v-else-if="syncState === 'cache'">{{ copy.syncCache }}</span>
            <span v-else>{{ copy.syncFallback }}</span>
            <button type="button" class="sb-text-link dlh-text-btn" :disabled="syncing" @click="refresh()">
              <span>{{ syncState === 'fallback' ? copy.retry : copy.refresh }}</span>
            </button>
          </div>
        </div>

        <div v-if="syncState === 'fallback' || syncState === 'cache'" class="dlh-notice" :class="`is-${syncState}`">
          <UiIcon :name="syncState === 'fallback' ? 'shield' : 'history'" :size="18" />
          <div class="dlh-notice-body">
            <strong>{{ syncState === 'fallback' ? copy.fallbackTitle : copy.cacheTitle }}</strong>
            <p>
              {{ syncState === 'fallback' ? copy.syncFallback : copy.syncCache }}
              <template v-if="error">（{{ error }}）</template>
            </p>
            <p v-if="lastSyncedAt" class="dlh-notice-time">
              {{ copy.lastSynced }}：{{ formatDateTime(lastSyncedAt) }}
            </p>
          </div>
          <button type="button" class="dlh-btn dlh-btn-ghost dlh-btn-sm" :disabled="syncing" @click="refresh()">
            {{ syncState === 'fallback' ? copy.retry : copy.refresh }}
          </button>
        </div>

        <Transition name="dlh-fade">
          <div v-if="feedback" class="dlh-feedback" role="status">
            <span class="dlh-feedback-icon"><UiIcon name="check" :size="15" /></span>
            <div class="dlh-feedback-body">
              <strong>{{ feedback.text }}</strong>
              <code v-if="feedback.url" class="dlh-feedback-url">{{ feedback.url }}</code>
              <p v-if="feedback.note" class="dlh-feedback-note">{{ feedback.note }}</p>
            </div>
          </div>
        </Transition>

        <ol class="dlh-list">
          <li
            v-for="release in releases"
            :key="release.version"
            class="dlh-item"
            :class="{ 'is-latest': isLatest(release) }"
          >
            <div class="dlh-item-main">
              <div class="dlh-item-head">
                <div class="dlh-version-line">
                  <span class="dlh-version">v{{ release.version }}</span>
                  <span v-if="isLatest(release)" class="dlh-badge dlh-badge--latest">
                    <UiIcon name="check" :size="12" />
                    {{ copy.latestBadge }}
                  </span>
                  <span v-else class="dlh-badge dlh-badge--history">{{ copy.historyBadge }}</span>
                  <span v-if="release.prerelease" class="dlh-badge dlh-badge--pre">{{ copy.prereleaseBadge }}</span>
                </div>
                <span class="dlh-date">
                  <UiIcon name="calendar" :size="14" />
                  {{ formatDate(release.publishedAt) }}
                </span>
              </div>

              <p class="dlh-title">{{ release.title }}</p>

              <div class="dlh-assets">
                <button
                  v-if="installerOf(release)"
                  type="button"
                  class="dlh-btn dlh-btn-primary"
                  @click="flow.requestDownload(release, installerOf(release)!)"
                >
                  <UiIcon name="download" :size="15" />
                  <span>{{ copy.downloadInstaller }}</span>
                  <small v-if="formatBytes(installerOf(release)!.size)">{{ formatBytes(installerOf(release)!.size) }}</small>
                </button>
                <button
                  v-if="portableOf(release)"
                  type="button"
                  class="dlh-btn dlh-btn-ghost"
                  @click="flow.requestDownload(release, portableOf(release)!)"
                >
                  <UiIcon name="download" :size="15" />
                  <span>{{ copy.downloadPortable }}</span>
                  <small v-if="formatBytes(portableOf(release)!.size)">{{ formatBytes(portableOf(release)!.size) }}</small>
                </button>
                <span v-if="!portableOf(release)" class="dlh-old-note">{{ copy.noteNoPortableForOld }}</span>
                <a
                  class="sb-text-link dlh-release-link"
                  :href="release.htmlUrl"
                  target="_blank"
                  rel="noopener noreferrer"
                >
                  <UiIcon name="github" :size="15" />
                  <span>{{ copy.openRelease }}</span>
                </a>
              </div>

              <div v-if="verifiableAssetsOf(release).length" class="dlh-verify">
                <div class="dlh-verify-head">
                  <UiIcon name="shield" :size="16" />
                  <span>{{ copy.checksumTitle }}</span>
                </div>
                <div class="dlh-verify-list">
                  <div v-for="asset in verifiableAssetsOf(release)" :key="asset.name" class="dlh-verify-row">
                    <span class="dlh-verify-file">{{ asset.name }}</span>
                    <code class="dlh-verify-hash">{{ assetSha256(asset) }}</code>
                    <button
                      type="button"
                      class="dlh-copy-btn"
                      :class="{ copied: copiedKey === `${release.version}:${asset.name}` }"
                      @click="copySha(`${release.version}:${asset.name}`, assetSha256(asset))"
                    >
                      {{ copiedKey === `${release.version}:${asset.name}` ? copy.copied : copy.copyChecksum }}
                    </button>
                  </div>
                </div>
              </div>

              <div v-if="release.notes" class="dlh-notes-wrap">
                <div class="dlh-notes" :class="{ expanded: expanded[release.version] }" v-html="renderNotesHtml(release.notes)"></div>
                <button type="button" class="sb-text-link dlh-text-btn dlh-notes-toggle" @click="toggleNotes(release.version)">
                  <span>{{ expanded[release.version] ? copy.hideNotes : copy.showNotes }}</span>
                </button>
              </div>
            </div>
          </li>
        </ol>

        <p class="dlh-data-note">
          {{ copy.dataNote }}<br />
          {{ copy.lastSynced }}：{{ lastSyncedAt ? formatDateTime(lastSyncedAt) : '—' }}
        </p>
      </div>
    </section>

    <DownloadSourceModal
      :open="modalOpen"
      :locale="locale"
      :release="pending?.release || null"
      :asset="pending?.asset || null"
      :selected="sourceId"
      :mode="modalMode"
      @close="flow.closeModal()"
      @confirm="flow.confirmSource"
    />
  </div>
</template>

<style scoped>
.dlh-page {
  position: relative;
}

.dlh-hero {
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

.dlh-hero-glow {
  position: absolute;
  inset: 0;
  z-index: -1;
  pointer-events: none;
  background-image: radial-gradient(rgba(148, 190, 255, 0.06) 1px, transparent 1px);
  background-size: 38px 38px;
  mask-image: linear-gradient(180deg, rgba(0, 0, 0, 0.5), transparent 72%);
  -webkit-mask-image: linear-gradient(180deg, rgba(0, 0, 0, 0.5), transparent 72%);
}

.dlh-hero-copy {
  max-width: 860px;
}

.dlh-hero-title {
  margin: 0;
  color: #f3f7ff;
  font-size: clamp(42px, 4.6vw, 64px);
  font-weight: 800;
  line-height: 1.15;
  letter-spacing: -0.035em;
  text-wrap: balance;
}

.dlh-title-line {
  display: block;
}

.dlh-title-glow {
  width: fit-content;
  padding-bottom: 0.06em;
  color: #8cebd9;
  background: var(--sb-title-gradient, linear-gradient(100deg, #8ff3d9 0%, #70dff1 37%, #8fc1ff 72%, #b6abff 100%));
  -webkit-background-clip: text;
  background-clip: text;
  -webkit-text-fill-color: transparent;
}

@supports not ((-webkit-background-clip: text) or (background-clip: text)) {
  .dlh-title-glow {
    color: #8cebd9;
    -webkit-text-fill-color: currentColor;
  }
}

.dlh-hero-lead {
  margin: 24px 0 0;
  max-width: 680px;
  color: #a7b8cf;
  font-size: 17px;
  line-height: 1.85;
  letter-spacing: 0.005em;
}

.dlh-hero-meta {
  display: flex;
  flex-wrap: wrap;
  gap: 9px;
  margin-top: 24px;
}

.dlh-meta-chip {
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

.dlh-meta-chip--version {
  border-color: rgba(130, 234, 214, 0.32);
  color: #8cebd9;
  background: rgba(130, 234, 214, 0.09);
}

.dlh-hero-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 14px;
  margin-top: 32px;
}

.dlh-back-icon {
  transform: rotate(180deg);
}

.dlh-section {
  padding-top: 56px;
}

.dlh-section-head {
  margin-bottom: 34px;
}

.dlh-toolbar {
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

.dlh-source-bar,
.dlh-sync-bar {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 9px;
  font-size: 13px;
  color: #9eb1c8;
}

.dlh-toolbar-label {
  color: #8298b3;
}

.dlh-source-pill {
  padding: 4px 10px;
  border-radius: 9px;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 12px;
  color: #8cebd9;
  background: rgba(130, 234, 214, 0.09);
  border: 1px solid rgba(130, 234, 214, 0.24);
}

.dlh-text-btn {
  padding: 0;
  border: none;
  background: none;
  font: inherit;
  cursor: pointer;
}

.dlh-text-btn:disabled {
  opacity: 0.55;
  cursor: default;
}

.dlh-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: #82ead6;
  box-shadow: 0 0 0 3px rgba(130, 234, 214, 0.12);
}

.dlh-sync-bar.is-cache .dlh-dot {
  background: #f1c986;
}

.dlh-sync-bar.is-fallback .dlh-dot {
  background: #ff9cb3;
}

.dlh-notice {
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

.dlh-notice.is-cache {
  border-color: rgba(120, 209, 245, 0.25);
  background: rgba(120, 209, 245, 0.07);
  color: #78d1f5;
}

.dlh-notice-body {
  flex: 1;
  min-width: 0;
}

.dlh-notice-body strong {
  display: block;
  font-size: 13.5px;
}

.dlh-notice-body p {
  margin: 3px 0 0;
  color: #9eb1c8;
}

.dlh-notice-time {
  font-size: 12px;
  color: #8298b3 !important;
}

.dlh-feedback {
  display: flex;
  align-items: flex-start;
  gap: 11px;
  margin-bottom: 18px;
  padding: 13px 16px;
  border: 1px solid rgba(130, 234, 214, 0.34);
  border-radius: 16px;
  background: rgba(130, 234, 214, 0.08);
}

.dlh-feedback-icon {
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

.dlh-feedback-body {
  min-width: 0;
  display: grid;
  gap: 4px;
}

.dlh-feedback-body strong {
  font-size: 13.5px;
  color: #eef4ff;
}

.dlh-feedback-url {
  overflow-wrap: anywhere;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 11.5px;
  color: #8cebd9;
}

.dlh-feedback-note {
  margin: 0;
  font-size: 12.5px;
  color: #f1c986;
}

.dlh-list {
  list-style: none;
  margin: 0;
  padding: 0;
  display: grid;
  gap: 16px;
}

.dlh-item {
  --accent-rgb: 124, 203, 255;
  position: relative;
  isolation: isolate;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 22px;
  background:
    radial-gradient(ellipse 70% 75% at 0% 0%, rgba(var(--accent-rgb), 0.06), transparent 66%),
    linear-gradient(155deg, rgba(13, 28, 46, 0.82), rgba(8, 17, 30, 0.92));
  box-shadow:
    0 26px 50px -36px rgba(0, 0, 0, 0.85),
    inset 0 1px 0 rgba(255, 255, 255, 0.035);
  transition: transform 0.35s cubic-bezier(0.2, 0.8, 0.2, 1), border-color 0.35s ease, box-shadow 0.35s ease;
}

.dlh-item::after {
  content: '';
  position: absolute;
  top: 0;
  left: 28px;
  width: 52px;
  height: 1px;
  background: linear-gradient(90deg, rgba(var(--accent-rgb), 0.85), transparent);
  opacity: 0.5;
}

.dlh-item:hover {
  transform: translateY(-3px);
  border-color: rgba(var(--accent-rgb), 0.3);
  box-shadow:
    0 34px 58px -36px rgba(0, 0, 0, 0.92),
    0 0 44px -22px rgba(var(--accent-rgb), 0.36),
    inset 0 1px 0 rgba(255, 255, 255, 0.055);
}

.dlh-item.is-latest {
  --accent-rgb: 126, 239, 213;
  border-color: rgba(130, 234, 214, 0.3);
}

.dlh-item-main {
  padding: 26px 28px;
}

.dlh-item-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  flex-wrap: wrap;
}

.dlh-version-line {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}

.dlh-version {
  color: #eef4ff;
  font-size: 24px;
  font-weight: 800;
  letter-spacing: -0.02em;
}

.dlh-date {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  color: #8298b3;
  font-size: 13px;
}

.dlh-badge {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 4px 10px;
  border-radius: 999px;
  font-size: 12px;
  font-weight: 650;
  letter-spacing: 0.015em;
}

.dlh-badge--latest {
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2, #7be6d4);
}

.dlh-badge--history {
  color: #9db3cd;
  background: rgba(147, 172, 205, 0.08);
  border: 1px solid rgba(155, 183, 220, 0.14);
}

.dlh-badge--pre {
  color: #f1c986;
  background: rgba(241, 201, 134, 0.12);
}

.dlh-title {
  margin: 8px 0 0;
  color: #9eb1c8;
  font-size: 14px;
  line-height: 1.7;
}

.dlh-assets {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 10px;
  margin-top: 16px;
}

.dlh-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  min-height: 42px;
  padding: 0 18px;
  border-radius: 13px;
  border: 1px solid transparent;
  font-family: inherit;
  font-size: 14px;
  font-weight: 700;
  line-height: 1.2;
  letter-spacing: 0.012em;
  white-space: nowrap;
  cursor: pointer;
  transition: transform 0.25s cubic-bezier(0.2, 0.8, 0.2, 1), box-shadow 0.25s ease,
    border-color 0.25s ease, background-color 0.25s ease, color 0.25s ease;
}

.dlh-btn:active {
  transform: translateY(0);
}

.dlh-btn-sm {
  min-height: 36px;
  padding: 0 14px;
  font-size: 13px;
}

.dlh-btn small {
  font-weight: 500;
  opacity: 0.72;
  font-size: 11.5px;
}

.dlh-btn-primary {
  border-color: rgba(190, 255, 243, 0.52);
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2 0%, #7be6d4 100%);
  box-shadow: 0 12px 30px -10px rgba(97, 224, 203, 0.48), inset 0 1px 0 rgba(255, 255, 255, 0.5);
}

.dlh-btn-primary:hover {
  background: linear-gradient(135deg, #b4f9e9 0%, #88eedd 100%);
  transform: translateY(-2px);
}

.dlh-btn-ghost {
  border-color: rgba(155, 187, 229, 0.2);
  color: #e9f2ff;
  background: rgba(14, 27, 46, 0.64);
  box-shadow: 0 10px 24px -18px rgba(0, 0, 0, 0.8), inset 0 1px 0 rgba(255, 255, 255, 0.055);
}

.dlh-btn-ghost:hover {
  border-color: rgba(126, 240, 209, 0.42);
  color: #f5fffd;
  background: rgba(19, 38, 61, 0.88);
  transform: translateY(-2px);
}

.dlh-old-note {
  color: #8298b3;
  font-size: 12.5px;
}

.dlh-release-link {
  margin-left: auto;
}

.dlh-verify {
  margin-top: 16px;
  padding: 13px 15px;
  border: 1px solid rgba(130, 234, 214, 0.2);
  border-radius: 14px;
  background: rgba(8, 17, 30, 0.45);
}

.dlh-verify-head {
  display: flex;
  align-items: center;
  gap: 7px;
  color: #eef4ff;
  font-size: 13.5px;
  font-weight: 700;
}

.dlh-verify-head :deep(.ui-icon) {
  color: #7eefd5;
}

.dlh-verify-list {
  display: grid;
  gap: 8px;
  margin-top: 10px;
}

.dlh-verify-row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 6px 10px;
}

.dlh-verify-file {
  flex: 0 0 auto;
  color: #9eb1c8;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 12px;
  word-break: break-all;
}

.dlh-verify-hash {
  flex: 1 1 260px;
  min-width: 0;
  color: #8cebd9;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 11.5px;
  line-height: 1.6;
  overflow-wrap: anywhere;
}

.dlh-copy-btn {
  flex: 0 0 auto;
  min-height: 28px;
  padding: 0 10px;
  border: 1px solid rgba(155, 187, 229, 0.22);
  border-radius: 8px;
  background: rgba(14, 27, 46, 0.7);
  color: #e9f2ff;
  font-family: inherit;
  font-size: 11.5px;
  font-weight: 650;
  cursor: pointer;
  transition: border-color 0.2s ease, background-color 0.2s ease, color 0.2s ease;
}

.dlh-copy-btn:hover {
  border-color: rgba(126, 240, 209, 0.45);
  background: rgba(19, 38, 61, 0.9);
}

.dlh-copy-btn.copied {
  border-color: rgba(130, 234, 214, 0.5);
  color: #04231f;
  background: linear-gradient(135deg, #a8f5e2, #7be6d4);
}

.dlh-notes-wrap {
  margin-top: 16px;
  padding-top: 14px;
  border-top: 1px solid rgba(155, 183, 220, 0.12);
}

.dlh-notes {
  position: relative;
  max-height: 104px;
  overflow: hidden;
  color: #9eb1c8;
  font-size: 13.5px;
  line-height: 1.8;
  mask-image: linear-gradient(180deg, #000 55%, transparent 100%);
}

.dlh-notes.expanded {
  max-height: none;
  mask-image: none;
}

.dlh-notes :deep(h2),
.dlh-notes :deep(h3),
.dlh-notes :deep(h4),
.dlh-notes :deep(h5) {
  margin: 14px 0 6px;
  color: #eef4ff;
  font-size: 14.5px;
  font-weight: 700;
}

.dlh-notes :deep(p) {
  margin: 6px 0;
}

.dlh-notes :deep(ul) {
  margin: 6px 0;
  padding-left: 20px;
}

.dlh-notes :deep(li) {
  margin: 3px 0;
}

.dlh-notes :deep(code) {
  padding: 1px 6px;
  border-radius: 6px;
  font-size: 12.5px;
  background: rgba(255, 255, 255, 0.06);
  color: #8cebd9;
}

.dlh-notes :deep(a) {
  color: #8cebd9;
}

.dlh-notes :deep(hr) {
  margin: 12px 0;
  border: none;
  border-top: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
}

.dlh-notes-toggle {
  margin-top: 8px;
}

.dlh-data-note {
  margin: 26px 0 0;
  font-size: 12.5px;
  line-height: 1.75;
  color: #8298b3;
}

.dlh-fade-enter-active,
.dlh-fade-leave-active {
  transition: opacity 0.18s ease;
}

.dlh-fade-enter-from,
.dlh-fade-leave-to {
  opacity: 0;
}

@media (max-width: 960px) {
  .dlh-hero {
    padding-top: 68px;
  }
  .dlh-section {
    padding-top: 40px;
  }
}

@media (max-width: 640px) {
  .dlh-hero {
    padding: 52px 0 28px;
  }
  .dlh-hero-title {
    font-size: clamp(32px, 9vw, 44px);
  }
  .dlh-hero-lead {
    margin-top: 18px;
    font-size: 15px;
    line-height: 1.8;
  }
  .dlh-hero-actions {
    margin-top: 26px;
  }
  .dlh-hero-actions .sb-button {
    width: 100%;
  }
  .dlh-section {
    padding-top: 28px;
  }
  .dlh-toolbar {
    align-items: flex-start;
    flex-direction: column;
  }
  .dlh-item {
    border-radius: 19px;
  }
  .dlh-item-main {
    padding: 20px 18px;
  }
  .dlh-version {
    font-size: 21px;
  }
  .dlh-assets .dlh-btn {
    flex: 1 1 auto;
  }
  .dlh-release-link {
    margin-left: 0;
  }
}
</style>
