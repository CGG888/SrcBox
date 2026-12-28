<script setup lang="ts">
import { computed, reactive } from 'vue'
import UiIcon from './UiIcon.vue'
import DownloadSourceModal from './DownloadSourceModal.vue'
import { useDownloadFlow } from './useDownloadFlow'
import {
  formatBytes,
  formatDate,
  formatDateTime,
  renderNotesHtml,
  useReleases,
  type ReleaseInfo,
} from './releases'

const props = withDefaults(defineProps<{ locale?: string }>(), { locale: 'zh' })

const { releases, source, syncing, error, lastSyncedAt, latest, refresh } = useReleases()
const flow = useDownloadFlow(() => props.locale)
const { copy, sourceId, selected, modalOpen, modalMode, pending, feedback } = flow

const expanded = reactive<Record<string, boolean>>({})
function toggleNotes(version: string) {
  expanded[version] = !expanded[version]
}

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
</script>

<template>
  <section class="dlh-page">
    <div class="sb-container">
      <header class="dlh-hero">
        <div>
          <p class="dlh-eyebrow"><span></span>VERSION HISTORY</p>
          <h1>{{ copy.historyTitle }}</h1>
          <p class="dlh-lead">{{ copy.historyLead }}</p>
          <p class="dlh-count">
            <UiIcon name="history" :size="14" />
            <span>{{ copy.historyCount(releases.length) }}</span>
          </p>
        </div>
        <a class="dlh-back" :href="downloadHref">
          <UiIcon name="arrow-right" :size="15" />
          <span>{{ copy.backToDownload }}</span>
        </a>
      </header>

      <div class="dlh-toolbar">
        <div class="dlh-source-bar">
          <span class="dlh-muted">{{ copy.sourceLabel }}</span>
          <code class="dlh-source-pill">{{ selected.label }}</code>
          <button type="button" class="dlh-link-btn" @click="flow.openSourcePicker()">
            <span>{{ copy.changeSource }}</span>
          </button>
        </div>
        <div class="dlh-sync-bar" :class="`is-${syncState}`">
          <span class="dlh-dot" aria-hidden="true"></span>
          <span v-if="syncState === 'syncing'">{{ copy.syncRefreshing }}</span>
          <span v-else-if="syncState === 'live'">{{ copy.syncLive }}</span>
          <span v-else-if="syncState === 'cache'">{{ copy.syncCache }}</span>
          <span v-else>{{ copy.syncFallback }}</span>
          <button type="button" class="dlh-link-btn" :disabled="syncing" @click="refresh()">
            {{ syncState === 'fallback' ? copy.retry : copy.refresh }}
          </button>
        </div>
      </div>

      <div v-if="syncState === 'fallback' || syncState === 'cache'" class="dlh-notice" :class="`is-${syncState}`">
        <UiIcon :name="syncState === 'fallback' ? 'shield' : 'history'" :size="18" />
        <div>
          <strong>{{ syncState === 'fallback' ? copy.fallbackTitle : copy.cacheTitle }}</strong>
          <p>
            {{ syncState === 'fallback' ? copy.syncFallback : copy.syncCache }}
            <template v-if="error">（{{ error }}）</template>
          </p>
          <p v-if="lastSyncedAt" class="dlh-muted">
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
                <UiIcon name="calendar" :size="13" />
                {{ formatDate(release.publishedAt) }}
              </span>
            </div>

            <p class="dlh-title">{{ release.title }}</p>

            <div class="dlh-assets">
              <button
                v-if="installerOf(release)"
                type="button"
                class="dlh-btn dlh-btn-primary dlh-btn-sm"
                @click="flow.requestDownload(release, installerOf(release)!)"
              >
                <UiIcon name="download" :size="15" />
                <span>{{ copy.downloadInstaller }}</span>
                <small v-if="formatBytes(installerOf(release)!.size)">{{ formatBytes(installerOf(release)!.size) }}</small>
              </button>
              <button
                v-if="portableOf(release)"
                type="button"
                class="dlh-btn dlh-btn-ghost dlh-btn-sm"
                @click="flow.requestDownload(release, portableOf(release)!)"
              >
                <UiIcon name="download" :size="15" />
                <span>{{ copy.downloadPortable }}</span>
                <small v-if="formatBytes(portableOf(release)!.size)">{{ formatBytes(portableOf(release)!.size) }}</small>
              </button>
              <span v-if="!portableOf(release)" class="dlh-muted dlh-old-note">{{ copy.noteNoPortableForOld }}</span>
              <a
                class="dlh-release-link"
                :href="release.htmlUrl"
                target="_blank"
                rel="noopener noreferrer"
              >
                <UiIcon name="github" :size="14" />
                <span>{{ copy.openRelease }}</span>
              </a>
            </div>

            <div v-if="release.notes" class="dlh-notes-wrap">
              <div class="dlh-notes" :class="{ expanded: expanded[release.version] }" v-html="renderNotesHtml(release.notes)"></div>
              <button type="button" class="dlh-link-btn dlh-notes-toggle" @click="toggleNotes(release.version)">
                {{ expanded[release.version] ? copy.hideNotes : copy.showNotes }}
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
  </section>
</template>

<style scoped>
.dlh-page {
  padding: 34px 0 56px;
}
.dlh-hero {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 20px;
  flex-wrap: wrap;
  margin-bottom: 18px;
}
.dlh-eyebrow {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  margin: 0 0 10px;
  font-size: 11px;
  font-weight: 800;
  letter-spacing: 0.16em;
  color: var(--sb-mint, #82ead6);
}
.dlh-eyebrow span {
  width: 18px;
  height: 2px;
  border-radius: 2px;
  background: var(--sb-mint, #82ead6);
}
.dlh-hero h1 {
  margin: 0;
  font-size: clamp(26px, 3.6vw, 36px);
  font-weight: 800;
  letter-spacing: -0.02em;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dlh-lead {
  margin: 9px 0 0;
  max-width: 680px;
  font-size: 14px;
  line-height: 1.65;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dlh-count {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  margin: 10px 0 0;
  font-size: 12px;
  color: var(--vp-c-text-3, #7388a2);
}
.dlh-back {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  height: 36px;
  padding: 0 13px;
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 10px;
  font-size: 12.5px;
  font-weight: 650;
  color: var(--sb-mint, #82ead6);
  text-decoration: none;
  background: rgba(130, 234, 214, 0.06);
}
.dlh-back :deep(svg) {
  transform: rotate(180deg);
}
.dlh-back:hover {
  background: rgba(130, 234, 214, 0.12);
}
.dlh-toolbar {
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
.dlh-source-bar,
.dlh-sync-bar {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  font-size: 12px;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dlh-muted {
  color: var(--vp-c-text-3, #7388a2);
}
.dlh-source-pill {
  padding: 3px 9px;
  border-radius: 8px;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 11.5px;
  color: var(--sb-mint, #82ead6);
  background: rgba(130, 234, 214, 0.09);
  border: 1px solid rgba(130, 234, 214, 0.22);
}
.dlh-link-btn {
  padding: 0;
  border: none;
  background: none;
  font-size: 12px;
  font-weight: 650;
  color: var(--sb-mint, #82ead6);
  cursor: pointer;
}
.dlh-link-btn:hover {
  text-decoration: underline;
  text-underline-offset: 3px;
}
.dlh-link-btn:disabled {
  opacity: 0.55;
  cursor: default;
}
.dlh-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--sb-mint, #82ead6);
  box-shadow: 0 0 0 3px rgba(130, 234, 214, 0.12);
}
.dlh-sync-bar.is-cache .dlh-dot {
  background: var(--sb-amber, #f1c986);
}
.dlh-sync-bar.is-fallback .dlh-dot {
  background: var(--sb-rose, #ff9cb3);
}
.dlh-notice {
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
.dlh-notice.is-cache {
  border-color: rgba(120, 209, 245, 0.25);
  background: rgba(120, 209, 245, 0.07);
  color: var(--sb-sky, #78d1f5);
}
.dlh-notice > div {
  flex: 1;
  min-width: 0;
}
.dlh-notice strong {
  display: block;
  font-size: 13px;
}
.dlh-notice p {
  margin: 3px 0 0;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dlh-feedback {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  margin-bottom: 14px;
  padding: 11px 14px;
  border: 1px solid rgba(130, 234, 214, 0.34);
  border-radius: 14px;
  background: rgba(130, 234, 214, 0.08);
}
.dlh-feedback-icon {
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
.dlh-feedback-body {
  min-width: 0;
  display: grid;
  gap: 4px;
}
.dlh-feedback-body strong {
  font-size: 13px;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dlh-feedback-url {
  overflow-wrap: anywhere;
  font-family: var(--vp-font-family-mono, Consolas, monospace);
  font-size: 11px;
  color: var(--sb-mint, #82ead6);
}
.dlh-feedback-note {
  margin: 0;
  font-size: 12px;
  color: #f1c986;
}
.dlh-list {
  list-style: none;
  margin: 0;
  padding: 0;
  display: grid;
  gap: 12px;
}
.dlh-item {
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
  border-radius: 18px;
  background: linear-gradient(160deg, rgba(14, 27, 46, 0.86) 0%, rgba(8, 17, 32, 0.9) 100%);
  transition: border-color 0.18s ease;
}
.dlh-item:hover {
  border-color: var(--sb-border-strong, rgba(155, 190, 234, 0.25));
}
.dlh-item.is-latest {
  border-color: rgba(130, 234, 214, 0.34);
  background: linear-gradient(160deg, rgba(130, 234, 214, 0.07) 0%, rgba(8, 17, 32, 0.92) 62%);
}
.dlh-item-main {
  padding: 16px 18px;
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
  gap: 7px;
}
.dlh-version {
  font-size: 19px;
  font-weight: 800;
  letter-spacing: -0.01em;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dlh-date {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  font-size: 12px;
  color: var(--vp-c-text-3, #7388a2);
}
.dlh-badge {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 2px 8px;
  border-radius: 999px;
  font-size: 10.5px;
  font-weight: 750;
}
.dlh-badge--latest {
  color: #04231f;
  background: linear-gradient(135deg, #a5f4e0, #78e5d4);
}
.dlh-badge--history {
  color: var(--vp-c-text-2, #a4b7ce);
  background: rgba(255, 255, 255, 0.06);
  border: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
}
.dlh-badge--pre {
  color: #f1c986;
  background: rgba(241, 201, 134, 0.12);
}
.dlh-title {
  margin: 6px 0 0;
  font-size: 13px;
  color: var(--vp-c-text-2, #a4b7ce);
}
.dlh-assets {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 12px;
}
.dlh-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  min-height: 38px;
  padding: 0 14px;
  border-radius: 10px;
  border: 1px solid transparent;
  font-size: 12.5px;
  font-weight: 700;
  cursor: pointer;
  transition: transform 0.15s ease, filter 0.15s ease, border-color 0.15s ease;
}
.dlh-btn:active {
  transform: translateY(1px);
}
.dlh-btn-sm {
  min-height: 34px;
  padding: 0 12px;
  font-size: 12px;
}
.dlh-btn small {
  font-weight: 500;
  opacity: 0.72;
  font-size: 11px;
}
.dlh-btn-primary {
  color: #04231f;
  background: linear-gradient(135deg, #a5f4e0, #78e5d4);
}
.dlh-btn-primary:hover {
  filter: brightness(1.05);
}
.dlh-btn-ghost {
  border-color: var(--sb-border-strong, rgba(155, 190, 234, 0.25));
  background: rgba(255, 255, 255, 0.035);
  color: var(--vp-c-text-1, #e8f0fb);
}
.dlh-btn-ghost:hover {
  border-color: rgba(130, 234, 214, 0.5);
  background: rgba(130, 234, 214, 0.08);
}
.dlh-old-note {
  font-size: 11.5px;
}
.dlh-release-link {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  margin-left: auto;
  font-size: 12px;
  font-weight: 600;
  color: var(--vp-c-text-2, #a4b7ce);
  text-decoration: none;
}
.dlh-release-link:hover {
  color: var(--sb-mint, #82ead6);
}
.dlh-notes-wrap {
  margin-top: 12px;
  padding-top: 10px;
  border-top: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
}
.dlh-notes {
  position: relative;
  max-height: 96px;
  overflow: hidden;
  font-size: 12.5px;
  line-height: 1.65;
  color: var(--vp-c-text-2, #a4b7ce);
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
  margin: 12px 0 5px;
  font-size: 13px;
  font-weight: 720;
  color: var(--vp-c-text-1, #e8f0fb);
}
.dlh-notes :deep(p) {
  margin: 5px 0;
}
.dlh-notes :deep(ul) {
  margin: 5px 0;
  padding-left: 18px;
}
.dlh-notes :deep(li) {
  margin: 2px 0;
}
.dlh-notes :deep(code) {
  padding: 1px 5px;
  border-radius: 5px;
  font-size: 11.5px;
  background: rgba(255, 255, 255, 0.06);
  color: var(--sb-mint, #82ead6);
}
.dlh-notes :deep(a) {
  color: var(--sb-mint, #82ead6);
}
.dlh-notes :deep(hr) {
  margin: 10px 0;
  border: none;
  border-top: 1px solid var(--sb-border, rgba(143, 178, 222, 0.16));
}
.dlh-notes-toggle {
  margin-top: 7px;
}
.dlh-data-note {
  margin: 18px 0 0;
  font-size: 11.5px;
  color: var(--vp-c-text-3, #7388a2);
}
.dlh-fade-enter-active,
.dlh-fade-leave-active {
  transition: opacity 0.18s ease;
}
.dlh-fade-enter-from,
.dlh-fade-leave-to {
  opacity: 0;
}
@media (max-width: 560px) {
  .dlh-page {
    padding: 20px 0 40px;
  }
  .dlh-item-main {
    padding: 14px;
  }
  .dlh-release-link {
    margin-left: 0;
  }
  .dlh-btn {
    flex: 1 1 auto;
  }
}
</style>
