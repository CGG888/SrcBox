<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import UiIcon from './UiIcon.vue'
import DownloadSourceModal from './DownloadSourceModal.vue'
import { useDownloadFlow } from './useDownloadFlow'
import {
  formatBytes,
  formatDate,
  formatDateTime,
  renderNotesHtml,
  useReleases,
  type ReleaseAsset,
} from './releases'

const props = withDefaults(defineProps<{ locale?: string }>(), { locale: 'zh' })

const { releases, source, syncing, error, lastSyncedAt, latest, refresh } = useReleases()
const flow = useDownloadFlow(() => props.locale)
const { copy, sourceId, selected, modalOpen, modalMode, pending, feedback } = flow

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
const notesOpen = ref(false)
watch(selectedVersion, () => {
  notesOpen.value = false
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
  <section class="dl-page">
    <div class="sb-container">
      <header class="dl-hero">
        <div class="dl-hero-copy">
          <p class="dl-eyebrow"><span></span>DOWNLOAD</p>
          <h1>{{ copy.pageTitle }}</h1>
          <p class="dl-lead">{{ copy.pageLead }}</p>
          <div v-if="selectedRelease" class="dl-hero-meta">
            <span class="dl-pill dl-pill--version">
              <UiIcon name="check" :size="13" />
              v{{ selectedRelease.version }}
            </span>
            <span class="dl-pill">
              <UiIcon name="calendar" :size="13" />
              {{ formatDate(selectedRelease.publishedAt) }}
            </span>
            <span class="dl-pill dl-pill--source">
              <UiIcon name="download" :size="13" />
              {{ copy.sourceLabel }}：{{ selected.label }}
            </span>
          </div>
        </div>
        <div class="dl-hero-actions">
          <a class="dl-nav-link" :href="historyHref">
            <UiIcon name="history" :size="16" />
            <span>{{ copy.historyLink }}</span>
          </a>
          <a class="dl-nav-link" :href="githubReleasesHref" target="_blank" rel="noopener noreferrer">
            <UiIcon name="github" :size="16" />
            <span>GitHub Releases</span>
          </a>
        </div>
      </header>

      <!-- Download source bar -->
      <div class="dl-toolbar">
        <div class="dl-source-bar">
          <span class="dl-source-bar-label">{{ copy.sourceLabel }}</span>
          <code class="dl-source-pill">{{ selected.label }}</code>
          <button type="button" class="dl-link-btn" @click="flow.openSourcePicker()">
            <UiIcon name="arrow-right" :size="14" />
            <span>{{ copy.changeSource }}</span>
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
            class="dl-link-btn dl-sync-refresh"
            :disabled="syncing"
            @click="refresh()"
          >
            <UiIcon name="history" :size="13" />
            <span>{{ syncState === 'fallback' ? copy.retry : copy.refresh }}</span>
          </button>
        </div>
      </div>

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
              <span class="dl-badge" :class="isLatest ? 'dl-badge--latest' : 'dl-badge--history'">
                <UiIcon :name="isLatest ? 'check' : 'history'" :size="13" />
                {{ isLatest ? copy.latestBadge : copy.historyBadge }}
              </span>
              <span v-if="selectedRelease.prerelease" class="dl-badge dl-badge--pre">{{ copy.prereleaseBadge }}</span>
              <h2>{{ selectedRelease.title }}</h2>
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
              <div class="dl-asset-icon"><UiIcon name="download" :size="21" /></div>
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
              <div class="dl-asset-icon"><UiIcon name="grid" :size="21" /></div>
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

          <div class="dl-card-links">
            <a class="dl-link-btn" :href="selectedRelease.htmlUrl" target="_blank" rel="noopener noreferrer">
              <UiIcon name="github" :size="14" />
              <span>{{ copy.openRelease }}</span>
            </a>
            <a class="dl-link-btn" :href="historyHref">
              <UiIcon name="history" :size="14" />
              <span>{{ copy.viewAllHistory }}</span>
            </a>
          </div>
        </article>

        <!-- Release notes card -->
        <aside class="dl-card dl-card--notes">
          <header class="dl-notes-head">
            <h3>
              <UiIcon name="book" :size="17" />
              <span>{{ copy.notesLabel }}</span>
            </h3>
            <button
              v-if="notesHtml"
              type="button"
              class="dl-link-btn"
              @click="notesOpen = !notesOpen"
            >
              <span>{{ notesOpen ? copy.hideNotes : copy.showNotes }}</span>
            </button>
          </header>
          <div v-if="notesHtml" class="dl-notes" :class="{ expanded: notesOpen }" v-html="notesHtml"></div>
          <p v-else class="dl-notes-empty">—</p>
        </aside>
      </div>

      <!-- History entry card -->
      <a class="dl-history-entry" :href="historyHref">
        <span class="dl-history-icon"><UiIcon name="history" :size="22" /></span>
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
  </section>
</template>

<style scoped>
.dl-page {
  padding: 34px 0 56px;
}
.dl-hero {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 24px;
  flex-wrap: wrap;
  margin-bottom: 22px;
}
.dl-eyebrow {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  margin: 0 0 10px;
  font-size: 11px;
  font-weight: 800;
  letter-spacing: 0.16em;
  color: var(--sb-mint, #82ead6);
}
.dl-eyebrow span {
  width: 18px;
  height: 2px;
  border-radius: 2px;
  background: var(--sb-mint, #82ead6);
}
.dl-hero h1 {
  margin: 0;
  font-size: clamp(28px, 4vw, 40px);
  font-weight: 800;
  letter-spacing: -0.02em;
  line-height: 1.15;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dl-lead {
  margin: 10px 0 0;
  max-width: 640px;
  font-size: 14px;
  line-height: 1.65;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-hero-meta {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 14px;
}
.dl-pill {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 4px 10px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 999px;
  font-size: 11.5px;
  font-weight: 600;
  color: var(--vp-c-text-2, #a4b7ce);
  background: rgba(255, 255, 255, 0.03);
}
.dl-pill--version {
  border-color: rgba(130, 234, 214, 0.4);
  color: var(--sb-mint, #82ead6);
  background: rgba(130, 234, 214, 0.08);
}
.dl-pill--source code,
.dl-pill--source {
  font-family: inherit;
}
.dl-hero-actions {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
}
.dl-nav-link {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  height: 36px;
  padding: 0 13px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 10px;
  font-size: 12.5px;
  font-weight: 650;
  color: var(--vp-c-text-2, #a4b7ce);
  text-decoration: none;
  background: rgba(255, 255, 255, 0.025);
  transition: border-color 0.18s ease, color 0.18s ease, background 0.18s ease;
}
.dl-nav-link:hover {
  color: var(--vp-c-text-1, #e8f0fb);
  border-color: var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  background: rgba(255, 255, 255, 0.05);
}
.dl-toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 10px 16px;
  margin-bottom: 14px;
  padding: 10px 14px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 14px;
  background: rgba(10, 21, 36, 0.72);
}
.dl-source-bar,
.dl-sync-bar {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  font-size: 12px;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-source-bar-label {
  color: var(--vp-c-text-3, #7388a2);
}
.dl-source-pill {
  padding: 3px 9px;
  border-radius: 8px;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 11.5px;
  color: var(--sb-mint, #82ead6);
  background: rgba(130, 234, 214, 0.09);
  border: 1px solid rgba(130, 234, 214, 0.22);
}
.dl-link-btn {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 0;
  border: none;
  background: none;
  font-size: 12px;
  font-weight: 650;
  color: var(--sb-mint, #82ead6);
  cursor: pointer;
  text-decoration: none;
}
.dl-link-btn:hover {
  filter: brightness(1.1);
  text-decoration: underline;
  text-underline-offset: 3px;
}
.dl-link-btn:disabled {
  opacity: 0.55;
  cursor: default;
}
.dl-sync-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--sb-mint, #82ead6);
  box-shadow: 0 0 0 3px rgba(130, 234, 214, 0.12);
}
.dl-sync-bar.is-cache .dl-sync-dot {
  background: var(--sb-amber, #f1c986);
  box-shadow: 0 0 0 3px rgba(241, 201, 134, 0.14);
}
.dl-sync-bar.is-fallback .dl-sync-dot {
  background: var(--sb-rose, #ff9cb3);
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
  gap: 10px;
  margin-bottom: 14px;
  padding: 12px 14px;
  border-radius: 14px;
  border: 1px solid rgba(241, 201, 134, 0.28);
  background: rgba(241, 201, 134, 0.07);
  color: #f1c986;
  font-size: 12.5px;
  line-height: 1.55;
}
.dl-notice.is-cache {
  border-color: rgba(120, 209, 245, 0.25);
  background: rgba(120, 209, 245, 0.07);
  color: var(--sb-sky, #78d1f5);
}
.dl-notice-body {
  flex: 1;
  min-width: 0;
}
.dl-notice-body strong {
  display: block;
  font-size: 13px;
}
.dl-notice-body p {
  margin: 3px 0 0;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-notice-time {
  font-size: 11.5px;
  color: var(--vp-c-text-3, #7388a2) !important;
}
.dl-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 7px;
  min-height: 40px;
  padding: 0 16px;
  border-radius: 11px;
  border: 1px solid transparent;
  font-size: 13px;
  font-weight: 700;
  cursor: pointer;
  white-space: nowrap;
  transition: transform 0.15s ease, filter 0.15s ease, border-color 0.15s ease, background 0.15s ease;
}
.dl-btn:active {
  transform: translateY(1px);
}
.dl-btn-sm {
  min-height: 32px;
  padding: 0 12px;
  font-size: 12px;
}
.dl-btn-primary {
  color: #04231f;
  background: linear-gradient(135deg, #a5f4e0, #78e5d4);
  box-shadow: 0 10px 24px -10px rgba(100, 226, 204, 0.55);
}
.dl-btn-primary:hover {
  filter: brightness(1.05);
}
.dl-btn-ghost {
  border-color: var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  background: rgba(255, 255, 255, 0.035);
  color: var(--vp-c-text-1, #e8f0fb);
}
.dl-btn-ghost:hover {
  border-color: rgba(130, 234, 214, 0.5);
  background: rgba(130, 234, 214, 0.08);
}
.dl-feedback {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  margin-bottom: 14px;
  padding: 11px 14px;
  border: 1px solid rgba(130, 234, 214, 0.34);
  border-radius: 14px;
  background: rgba(130, 234, 214, 0.08);
}
.dl-feedback-icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: 0 0 auto;
  width: 24px;
  height: 24px;
  border-radius: 50%;
  color: #04231f;
  background: var(--sb-mint, #82ead6);
}
.dl-feedback-body {
  min-width: 0;
  display: grid;
  gap: 4px;
}
.dl-feedback-body strong {
  font-size: 13px;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dl-feedback-url {
  display: block;
  overflow-wrap: anywhere;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 11px;
  color: var(--sb-mint, #82ead6);
}
.dl-feedback-note {
  margin: 0;
  font-size: 12px;
  color: #f1c986;
}
.dl-grid {
  display: grid;
  grid-template-columns: minmax(0, 1.35fr) minmax(0, 1fr);
  gap: 16px;
  align-items: start;
}
.dl-card {
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 22px;
  background: linear-gradient(160deg, rgba(14, 27, 46, 0.92) 0%, rgba(8, 17, 32, 0.94) 100%);
  box-shadow: 0 20px 50px -32px rgba(0, 0, 0, 0.7);
}
.dl-card--main {
  padding: 22px;
}
.dl-card-heading h2 {
  margin: 10px 0 0;
  font-size: 21px;
  font-weight: 760;
  line-height: 1.3;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dl-card-sub {
  margin: 5px 0 0;
  font-size: 12.5px;
  color: var(--vp-c-text-3, #7388a2);
}
.dl-badge {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  margin-right: 6px;
  padding: 3px 9px;
  border-radius: 999px;
  font-size: 11px;
  font-weight: 750;
  letter-spacing: 0.02em;
}
.dl-badge--latest {
  color: #04231f;
  background: linear-gradient(135deg, #a5f4e0, #78e5d4);
}
.dl-badge--history {
  color: var(--vp-c-text-2, #a4b7ce);
  background: rgba(255, 255, 255, 0.07);
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
}
.dl-badge--pre {
  color: #f1c986;
  background: rgba(241, 201, 134, 0.12);
}
.dl-version-row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px 12px;
  margin: 18px 0 16px;
  padding: 12px 14px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 14px;
  background: rgba(255, 255, 255, 0.025);
}
.dl-select-label {
  font-size: 12px;
  font-weight: 650;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-select-wrap {
  position: relative;
}
.dl-select {
  height: 34px;
  padding: 0 28px 0 11px;
  border-radius: 9px;
  border: 1px solid var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  background: #0a1524;
  color: var(--vp-c-text-1, #e8f0fb);
  font-size: 12.5px;
  font-weight: 650;
  cursor: pointer;
}
.dl-select:focus {
  outline: 2px solid rgba(130, 234, 214, 0.5);
  outline-offset: 1px;
}
.dl-select-hint {
  margin: 0;
  flex: 1 1 200px;
  font-size: 11.5px;
  line-height: 1.5;
  color: var(--vp-c-text-3, #7388a2);
}
.dl-assets {
  display: grid;
  gap: 10px;
}
.dl-asset {
  display: flex;
  align-items: center;
  gap: 13px;
  flex-wrap: wrap;
  padding: 14px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 16px;
  background: rgba(255, 255, 255, 0.025);
}
.dl-asset--primary {
  border-color: rgba(130, 234, 214, 0.28);
  background: linear-gradient(135deg, rgba(130, 234, 214, 0.08), rgba(120, 209, 245, 0.04));
}
.dl-asset-icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: 0 0 auto;
  width: 42px;
  height: 42px;
  border-radius: 13px;
  color: var(--sb-mint, #82ead6);
  background: rgba(130, 234, 214, 0.1);
  border: 1px solid rgba(130, 234, 214, 0.2);
}
.dl-asset-copy {
  flex: 1 1 200px;
  min-width: 0;
  display: grid;
  gap: 3px;
}
.dl-asset-copy strong {
  font-size: 14px;
  font-weight: 720;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dl-asset-copy span {
  font-size: 12px;
  line-height: 1.5;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-asset-copy small {
  font-size: 11px;
  color: var(--vp-c-text-3, #7388a2);
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  word-break: break-all;
}
.dl-asset-missing {
  margin: 0;
  font-size: 12px;
  color: var(--vp-c-text-3, #7388a2);
}
.dl-card-links {
  display: flex;
  flex-wrap: wrap;
  gap: 16px;
  margin-top: 16px;
}
.dl-card--notes {
  padding: 18px 18px 20px;
}
.dl-notes-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  margin-bottom: 10px;
}
.dl-notes-head h3 {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  margin: 0;
  font-size: 14px;
  font-weight: 720;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dl-notes {
  position: relative;
  max-height: 250px;
  overflow: hidden;
  font-size: 12.5px;
  line-height: 1.7;
  color: var(--vp-c-text-2, #a4b7ce);
  mask-image: linear-gradient(180deg, #000 72%, transparent 100%);
}
.dl-notes.expanded {
  max-height: none;
  mask-image: none;
}
.dl-notes :deep(h2),
.dl-notes :deep(h3),
.dl-notes :deep(h4),
.dl-notes :deep(h5) {
  margin: 14px 0 6px;
  font-size: 13.5px;
  font-weight: 720;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dl-notes :deep(p) {
  margin: 6px 0;
}
.dl-notes :deep(ul) {
  margin: 6px 0;
  padding-left: 18px;
}
.dl-notes :deep(li) {
  margin: 3px 0;
}
.dl-notes :deep(code) {
  padding: 1px 5px;
  border-radius: 5px;
  font-size: 11.5px;
  background: rgba(255, 255, 255, 0.06);
  color: var(--sb-mint, #82ead6);
}
.dl-notes :deep(a) {
  color: var(--sb-mint, #82ead6);
}
.dl-notes :deep(hr) {
  margin: 10px 0;
  border: none;
  border-top: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
}
.dl-notes :deep(blockquote) {
  margin: 6px 0;
  padding-left: 10px;
  border-left: 2px solid var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  color: var(--vp-c-text-3, #7388a2);
}
.dl-notes-empty {
  margin: 0;
  color: var(--vp-c-text-3, #7388a2);
}
.dl-history-entry {
  display: flex;
  align-items: center;
  gap: 13px;
  margin-top: 16px;
  padding: 15px 17px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 16px;
  background: rgba(10, 21, 36, 0.6);
  color: var(--vp-c-text-1, #e8f0fb);
  text-decoration: none;
  transition: border-color 0.18s ease, transform 0.18s ease, background 0.18s ease;
}
.dl-history-entry:hover {
  border-color: rgba(130, 234, 214, 0.45);
  background: rgba(130, 234, 214, 0.06);
  transform: translateY(-1px);
}
.dl-history-icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: 0 0 auto;
  width: 40px;
  height: 40px;
  border-radius: 12px;
  color: var(--sb-mint, #82ead6);
  background: rgba(130, 234, 214, 0.1);
}
.dl-history-copy {
  flex: 1;
  min-width: 0;
  display: grid;
  gap: 3px;
}
.dl-history-copy strong {
  font-size: 13.5px;
}
.dl-history-copy small {
  font-size: 12px;
  line-height: 1.5;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dl-data-note {
  margin: 18px 0 0;
  font-size: 11.5px;
  line-height: 1.6;
  color: var(--vp-c-text-3, #7388a2);
}
.dl-fade-enter-active,
.dl-fade-leave-active {
  transition: opacity 0.18s ease;
}
.dl-fade-enter-from,
.dl-fade-leave-to {
  opacity: 0;
}
@media (max-width: 860px) {
  .dl-grid {
    grid-template-columns: 1fr;
  }
  .dl-card--main {
    padding: 18px;
  }
}
@media (max-width: 560px) {
  .dl-page {
    padding: 20px 0 40px;
  }
  .dl-asset {
    align-items: flex-start;
  }
  .dl-asset .dl-btn {
    width: 100%;
  }
  .dl-toolbar {
    align-items: flex-start;
    flex-direction: column;
  }
}
</style>
