import { computed, readonly, ref, onMounted } from 'vue'
import fallbackSnapshot from './releasesFallback.json'

/**
 * Release data automatically synced from the GitHub Releases API.
 *
 * Synced fields per release:
 *  - version / tagName / title
 *  - publishedAt (ISO timestamp)
 *  - prerelease / htmlUrl
 *  - notes (release body, rendered with a small HTML-escaping markdown renderer)
 *  - assets[{ name, size, downloadUrl, sha256, kind: installer | portable | other }]
 *
 * Trigger timing:
 *  - page mount: render the build-time snapshot immediately, then revalidate in the background
 *  - every 10 minutes while the page stays open
 *  - when the tab becomes visible / window regains focus and data is older than 60 seconds
 *  - manual refresh button on the download / history pages
 *
 * Fallback:
 *  - last successful API response cached in localStorage (shown instantly on the next visit)
 *  - build-time snapshot (`releasesFallback.json`, refreshed by `scripts/sync-downloads.mjs`)
 */

export type AssetKind = 'installer' | 'portable' | 'other'

export interface ReleaseAsset {
  name: string
  size: number
  downloadUrl: string
  sha256?: string
  kind: AssetKind
}

export interface ReleaseInfo {
  version: string
  tagName: string
  title: string
  publishedAt: string
  prerelease: boolean
  htmlUrl: string
  notes: string
  assets: ReleaseAsset[]
}

export type ReleaseDataSource = 'live' | 'cache' | 'fallback'

const REPO = 'CGG888/SrcBox'
const API_BASE = `https://api.github.com/repos/${REPO}/releases`
const CACHE_KEY = 'srcbox_releases_cache_v3'
const CACHE_SCHEMA = 3
const CACHE_MAX_AGE_MS = 30 * 60 * 1000
const REVALIDATE_AFTER_MS = 60 * 1000
const REFRESH_INTERVAL_MS = 10 * 60 * 1000
const FETCH_TIMEOUT_MS = 12000

function normalizeVersion(tag: unknown): string | null {
  if (typeof tag !== 'string') return null
  const version = tag.trim().replace(/^v/i, '')
  return /^\d+(?:\.\d+){1,3}(?:[-+][0-9A-Za-z.-]+)?$/.test(version) ? version : null
}

function compareVersions(a: string, b: string): number {
  const parse = (value: string) =>
    value.split(/[-+]/)[0].split('.').slice(0, 4).map((part) => Number(part) || 0)
  const pa = parse(a)
  const pb = parse(b)
  const len = Math.max(pa.length, pb.length)
  for (let i = 0; i < len; i++) {
    const diff = (pa[i] || 0) - (pb[i] || 0)
    if (diff !== 0) return diff
  }
  const aPre = /[-+]/.test(a) ? 1 : 0
  const bPre = /[-+]/.test(b) ? 1 : 0
  return aPre - bPre
}

function normalizeSha256(value: unknown): string | undefined {
  if (typeof value !== 'string') return undefined
  const raw = value.trim().toLowerCase()
  const hex = raw.startsWith('sha256:') ? raw.slice(7) : raw
  return /^[0-9a-f]{64}$/.test(hex) ? hex : undefined
}

function classifyAsset(name: string): AssetKind {
  const lower = name.toLowerCase()
  if (lower.endsWith('.exe') && (lower.includes('setup') || lower.includes('srcbox'))) return 'installer'
  if (lower.endsWith('.zip') && !lower.includes('libmpv')) return 'portable'
  return 'other'
}

interface RawAsset {
  name?: unknown
  size?: unknown
  downloadUrl?: unknown
  browser_download_url?: unknown
  sha256?: unknown
  digest?: unknown
}

interface RawRelease {
  version?: unknown
  tagName?: unknown
  tag_name?: unknown
  title?: unknown
  name?: unknown
  publishedAt?: unknown
  published_at?: unknown
  created_at?: unknown
  prerelease?: unknown
  htmlUrl?: unknown
  html_url?: unknown
  notes?: unknown
  body?: unknown
  assets?: unknown
}

function normalizeRelease(raw: RawRelease): ReleaseInfo | null {
  if (!raw || typeof raw !== 'object') return null
  const tagName = String(raw.tagName ?? raw.tag_name ?? '').trim()
  const version = normalizeVersion(raw.version ?? tagName)
  if (!version) return null
  const rawAssets = Array.isArray(raw.assets) ? (raw.assets as RawAsset[]) : []
  const assets: ReleaseAsset[] = rawAssets
    .filter((asset) => asset && typeof asset.name === 'string' && asset.name.length > 0)
    .map((asset) => ({
      name: String(asset.name),
      size: Number(asset.size) || 0,
      downloadUrl: String(asset.downloadUrl ?? asset.browser_download_url ?? ''),
      sha256: normalizeSha256(asset.sha256 ?? asset.digest),
      kind: classifyAsset(String(asset.name)),
    }))
  if (!assets.some((asset) => asset.kind === 'installer' || asset.kind === 'portable')) return null
  const publishedAt = String(raw.publishedAt ?? raw.published_at ?? raw.created_at ?? '')
  return {
    version,
    tagName: tagName || `v${version}`,
    title: String(raw.title ?? raw.name ?? `SrcBox v${version}`),
    publishedAt,
    prerelease: Boolean(raw.prerelease),
    htmlUrl: String(raw.htmlUrl ?? raw.html_url ?? `https://github.com/${REPO}/releases/tag/${tagName || `v${version}`}`),
    notes: String(raw.notes ?? raw.body ?? ''),
    assets,
  }
}

function normalizeList(rawList: unknown): ReleaseInfo[] {
  if (!Array.isArray(rawList)) return []
  const list = rawList.map((item) => normalizeRelease(item as RawRelease)).filter(Boolean) as ReleaseInfo[]
  return list.sort((a, b) => {
    const byVersion = compareVersions(b.version, a.version)
    if (byVersion !== 0) return byVersion
    return String(b.publishedAt).localeCompare(String(a.publishedAt))
  })
}

const fallbackRaw = fallbackSnapshot as { syncedAt?: string; releases?: unknown }
const fallbackReleases = normalizeList(fallbackRaw.releases)

// Asset SHA-256 digests from the bundled snapshot. They are used to backfill records
// written by older caches or returned by the API without a `digest` field.
const fallbackChecksums = new Map<string, Map<string, string>>()
for (const release of fallbackReleases) {
  const byName = new Map<string, string>()
  for (const asset of release.assets) {
    if (asset.sha256) byName.set(asset.name, asset.sha256)
  }
  if (byName.size > 0) fallbackChecksums.set(release.version, byName)
}

function mergeFallbackChecksums(list: ReleaseInfo[]): ReleaseInfo[] {
  return list.map((release) => {
    const known = fallbackChecksums.get(release.version)
    if (!known) return release
    let changed = false
    const assets = release.assets.map((asset) => {
      if (asset.sha256) return asset
      const sha256 = known.get(asset.name)
      if (!sha256) return asset
      changed = true
      return { ...asset, sha256 }
    })
    return changed ? { ...release, assets } : release
  })
}

function hasChecksumCoverage(list: ReleaseInfo[]): boolean {
  return list.some((release) => release.assets.some((asset) => !!asset.sha256))
}

const releases = ref<ReleaseInfo[]>(mergeFallbackChecksums(fallbackReleases))
const source = ref<ReleaseDataSource>('fallback')
const syncing = ref(false)
const error = ref('')
const lastSyncedAt = ref<string>(typeof fallbackRaw.syncedAt === 'string' ? fallbackRaw.syncedAt : '')

let initialized = false
let inFlight: Promise<void> | null = null
let lastFetchAt = 0
let listenersBound = false

function readCache(): { fetchedAt: number; releases: ReleaseInfo[] } | null {
  if (typeof window === 'undefined') return null
  try {
    const raw = window.localStorage.getItem(CACHE_KEY)
    if (!raw) return null
    const parsed = JSON.parse(raw) as { schema?: unknown; fetchedAt?: unknown; releases?: unknown }
    // Cached data written before the checksum fields existed (schema < 3) must never shadow
    // the bundled snapshot, otherwise the download page shows "no SHA-256" for every version.
    if (parsed.schema !== CACHE_SCHEMA) return null
    if (typeof parsed.fetchedAt !== 'number' || Date.now() - parsed.fetchedAt > CACHE_MAX_AGE_MS) return null
    const list = mergeFallbackChecksums(normalizeList(parsed.releases))
    if (list.length === 0 || !hasChecksumCoverage(list)) return null
    return { fetchedAt: parsed.fetchedAt, releases: list }
  } catch {
    return null
  }
}

function writeCache(list: ReleaseInfo[]): void {
  if (typeof window === 'undefined') return
  try {
    window.localStorage.setItem(
      CACHE_KEY,
      JSON.stringify({ schema: CACHE_SCHEMA, fetchedAt: Date.now(), releases: list })
    )
  } catch {
    // Storage may be full or blocked; the in-memory state still works.
  }
}

async function fetchPage(page: number, signal: AbortSignal): Promise<RawRelease[]> {
  const response = await fetch(`${API_BASE}?per_page=100&page=${page}`, {
    signal,
    headers: { Accept: 'application/vnd.github+json' },
  })
  if (!response.ok) throw new Error(`GitHub API ${response.status}`)
  const data = await response.json()
  if (!Array.isArray(data)) throw new Error('Unexpected releases payload')
  return data as RawRelease[]
}

async function fetchAllReleases(): Promise<ReleaseInfo[]> {
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), FETCH_TIMEOUT_MS)
  try {
    const raw: RawRelease[] = []
    for (let page = 1; page <= 10; page++) {
      const batch = await fetchPage(page, controller.signal)
      raw.push(...batch)
      if (batch.length < 100) break
    }
    const list = normalizeList(raw)
    if (list.length === 0) throw new Error('No releases returned')
    return list
  } finally {
    clearTimeout(timer)
  }
}

export async function refreshReleases(force = false): Promise<void> {
  if (inFlight) return inFlight
  if (!force && lastFetchAt > 0 && Date.now() - lastFetchAt < REVALIDATE_AFTER_MS) return
  syncing.value = true
  inFlight = (async () => {
    try {
      const list = mergeFallbackChecksums(await fetchAllReleases())
      if (!hasChecksumCoverage(list)) {
        console.warn('[downloads] GitHub release assets returned no SHA-256 digest')
      }
      releases.value = list
      source.value = 'live'
      error.value = ''
      lastFetchAt = Date.now()
      lastSyncedAt.value = new Date(lastFetchAt).toISOString()
      writeCache(list)
    } catch (err) {
      const reason = err instanceof Error ? err.message : String(err)
      error.value = reason
      lastFetchAt = Date.now()
      // Keep the already loaded cache or bundled snapshot; never replace releases with an
      // empty list when GitHub is rate limited (403) or offline.
    } finally {
      syncing.value = false
      inFlight = null
    }
  })()
  return inFlight
}

function bindGlobalRefresh(): void {
  if (listenersBound || typeof window === 'undefined') return
  listenersBound = true
  const maybeRefresh = () => {
    if (document.visibilityState === 'hidden') return
    if (Date.now() - lastFetchAt >= REVALIDATE_AFTER_MS) void refreshReleases()
  }
  document.addEventListener('visibilitychange', maybeRefresh)
  window.addEventListener('focus', maybeRefresh)
  window.setInterval(() => {
    if (document.visibilityState !== 'hidden') void refreshReleases()
  }, REFRESH_INTERVAL_MS)
}

function ensureLoaded(): void {
  if (!initialized) {
    initialized = true
    if (typeof window !== 'undefined') {
      const cached = readCache()
      if (cached) {
        releases.value = cached.releases
        source.value = 'cache'
        lastSyncedAt.value = new Date(cached.fetchedAt).toISOString()
      }
      bindGlobalRefresh()
    }
  }
  void refreshReleases()
}

export function useReleases() {
  onMounted(() => ensureLoaded())
  const latest = computed<ReleaseInfo | null>(() => {
    const list = releases.value
    return list.find((item) => !item.prerelease) || list[0] || null
  })
  return {
    releases: readonly(releases),
    source: readonly(source),
    syncing: readonly(syncing),
    error: readonly(error),
    lastSyncedAt: readonly(lastSyncedAt),
    latest,
    refresh: () => refreshReleases(true),
  }
}

// ---------------------------------------------------------------------------
// Download source selection
// ---------------------------------------------------------------------------

export type DownloadSourceId =
  | 'direct'
  | 'gh-proxy'
  | 'gh-proxy-v6'
  | 'gh-proxy-cdn'
  | 'gh-proxy-v4'
  | 'gh-proxy-cn'

export type DownloadSourceKind = 'direct' | 'prefix'

export interface DownloadSourceDef {
  id: DownloadSourceId
  label: string
  shortLabel: string
  baseUrl: string
  kind: DownloadSourceKind
  supportsReleaseAssets: boolean
  recommended?: boolean
}

/**
 * Mirrors offered on the download pages. `direct` is always kept as the plain GitHub link;
 * every mirror simply prefixes the full GitHub release URL. `gh-proxy-cn` uses the
 * https://gh.gh-proxy.cn/github/<full GitHub link> form, which is the same prefix rule with
 * the /github/ path baked into its base URL.
 */
export const DOWNLOAD_SOURCES: DownloadSourceDef[] = [
  {
    id: 'direct',
    label: 'GitHub',
    shortLabel: 'GitHub',
    baseUrl: '',
    kind: 'direct',
    supportsReleaseAssets: true,
  },
  {
    id: 'gh-proxy',
    label: 'https://gh-proxy.com/',
    shortLabel: 'gh-proxy.com',
    baseUrl: 'https://gh-proxy.com/',
    kind: 'prefix',
    supportsReleaseAssets: true,
    recommended: true,
  },
  {
    id: 'gh-proxy-v6',
    label: 'https://v6.gh-proxy.org/',
    shortLabel: 'v6.gh-proxy.org',
    baseUrl: 'https://v6.gh-proxy.org/',
    kind: 'prefix',
    supportsReleaseAssets: true,
  },
  {
    id: 'gh-proxy-cdn',
    label: 'https://cdn.gh-proxy.org/',
    shortLabel: 'cdn.gh-proxy.org',
    baseUrl: 'https://cdn.gh-proxy.org/',
    kind: 'prefix',
    supportsReleaseAssets: true,
  },
  {
    id: 'gh-proxy-v4',
    label: 'https://v4.gh-proxy.org/',
    shortLabel: 'v4.gh-proxy.org',
    baseUrl: 'https://v4.gh-proxy.org/',
    kind: 'prefix',
    supportsReleaseAssets: true,
  },
  {
    id: 'gh-proxy-cn',
    label: 'https://gh.gh-proxy.cn/github/',
    shortLabel: 'gh.gh-proxy.cn',
    baseUrl: 'https://gh.gh-proxy.cn/github/',
    kind: 'prefix',
    supportsReleaseAssets: true,
  },
]

export const DEFAULT_DOWNLOAD_SOURCE_ID: DownloadSourceId = 'gh-proxy'

const SOURCE_KEY = 'srcbox_download_source_v1'

export function isDownloadSourceId(value: unknown): value is DownloadSourceId {
  return typeof value === 'string' && DOWNLOAD_SOURCES.some((item) => item.id === value)
}

function readSource(): DownloadSourceId {
  if (typeof window === 'undefined') return DEFAULT_DOWNLOAD_SOURCE_ID
  try {
    const saved = window.localStorage.getItem(SOURCE_KEY)
    if (isDownloadSourceId(saved)) return saved
    // Legacy choices such as gcore.jsdelivr.net are no longer offered; drop them so the
    // default mirror is used instead of a dead source.
    if (saved) window.localStorage.removeItem(SOURCE_KEY)
  } catch { /* ignore */ }
  return DEFAULT_DOWNLOAD_SOURCE_ID
}

const downloadSource = ref<DownloadSourceId>(DEFAULT_DOWNLOAD_SOURCE_ID)

export function useDownloadSource() {
  onMounted(() => {
    const saved = readSource()
    if (saved !== downloadSource.value) downloadSource.value = saved
  })
  const selected = computed(
    () => DOWNLOAD_SOURCES.find((item) => item.id === downloadSource.value) || DOWNLOAD_SOURCES[0]
  )
  const selectSource = (id: DownloadSourceId) => {
    if (!isDownloadSourceId(id)) return
    downloadSource.value = id
    if (typeof window !== 'undefined') {
      try { window.localStorage.setItem(SOURCE_KEY, id) } catch { /* ignore */ }
    }
  }
  return { sourceId: readonly(downloadSource), selected, selectSource }
}

export interface ResolvedDownload {
  /** URL that actually starts the download. */
  url: string
  /** Source requested by the user. */
  requested: DownloadSourceId
  /** Source that actually serves the bytes. */
  effective: DownloadSourceId
  /** Original github.com release asset URL, before any mirror prefix. */
  directUrl: string
  /** Set when the requested source cannot serve Release binaries. */
  note?: string
}

export function directAssetUrl(release: ReleaseInfo, asset: ReleaseAsset): string {
  if (asset.downloadUrl) return asset.downloadUrl
  return `https://github.com/${REPO}/releases/download/${release.tagName}/${asset.name}`
}

/** Joins a mirror base and the full GitHub URL with exactly one slash at the boundary. */
export function buildSourceUrl(source: DownloadSourceDef, direct: string): string {
  const target = (direct || '').trim()
  if (source.kind === 'direct' || !source.baseUrl) return target
  const base = source.baseUrl.endsWith('/') ? source.baseUrl : `${source.baseUrl}/`
  return `${base}${target.replace(/^\/+/, '')}`
}

export function sourceDisplayLabel(source: DownloadSourceDef, directLabel: string): string {
  return source.id === 'direct' ? directLabel : source.label
}

export function resolveDownloadUrl(
  release: ReleaseInfo,
  asset: ReleaseAsset,
  sourceId: DownloadSourceId
): ResolvedDownload {
  const direct = directAssetUrl(release, asset)
  const source = DOWNLOAD_SOURCES.find((item) => item.id === sourceId) || DOWNLOAD_SOURCES[0]
  return {
    url: buildSourceUrl(source, direct),
    requested: source.id,
    effective: source.id,
    directUrl: direct,
  }
}

// ---------------------------------------------------------------------------
// Formatting / tiny safe markdown renderer
// ---------------------------------------------------------------------------

export function formatDate(iso: string): string {
  if (!iso) return ''
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return iso
  const y = date.getFullYear()
  const m = String(date.getMonth() + 1).padStart(2, '0')
  const d = String(date.getDate()).padStart(2, '0')
  return `${y}-${m}-${d}`
}

export function formatDateTime(iso: string): string {
  if (!iso) return ''
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return iso
  const hh = String(date.getHours()).padStart(2, '0')
  const mm = String(date.getMinutes()).padStart(2, '0')
  return `${formatDate(iso)} ${hh}:${mm}`
}

export function assetSha256(asset: ReleaseAsset | null | undefined): string {
  return asset?.sha256 ? `sha256:${asset.sha256}` : ''
}

export function formatBytes(bytes: number): string {
  if (!bytes || bytes <= 0) return ''
  if (bytes < 1024 * 1024) return `${Math.max(1, Math.round(bytes / 1024))} KB`
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`
}

function escapeHtml(value: string): string {
  return value
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;')
}

function renderInline(text: string): string {
  let out = escapeHtml(text)
  out = out.replace(/`([^`]+)`/g, '<code>$1</code>')
  out = out.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
  out = out.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$2" target="_blank" rel="noopener noreferrer">$1</a>')
  return out
}

/** Escapes all HTML first, then converts a small safe subset of markdown to HTML. */
export function renderNotesHtml(markdown: string): string {
  const lines = String(markdown || '').replace(/\r\n?/g, '\n').split('\n')
  const html: string[] = []
  let inList = false
  const closeList = () => {
    if (inList) {
      html.push('</ul>')
      inList = false
    }
  }
  for (const rawLine of lines) {
    const line = rawLine.trimEnd()
    if (!line.trim()) {
      closeList()
      continue
    }
    if (/^\s*---+\s*$/.test(line)) {
      closeList()
      html.push('<hr />')
      continue
    }
    const heading = line.match(/^(#{1,4})\s+(.*)$/)
    if (heading) {
      closeList()
      const level = Math.min(6, heading[1].length + 1)
      html.push(`<h${level}>${renderInline(heading[2])}</h${level}>`)
      continue
    }
    const bullet = line.match(/^\s*[-*+]\s+(.*)$/)
    if (bullet) {
      if (!inList) {
        html.push('<ul>')
        inList = true
      }
      html.push(`<li>${renderInline(bullet[1])}</li>`)
      continue
    }
    const numbered = line.match(/^\s*\d+[.)]\s+(.*)$/)
    if (numbered) {
      if (!inList) {
        html.push('<ul class="dl-notes-numbered">')
        inList = true
      }
      html.push(`<li>${renderInline(numbered[1])}</li>`)
      continue
    }
    const quote = line.match(/^\s*>\s?(.*)$/)
    if (quote) {
      closeList()
      html.push(`<blockquote>${renderInline(quote[1])}</blockquote>`)
      continue
    }
    closeList()
    html.push(`<p>${renderInline(line)}</p>`)
  }
  closeList()
  return html.join('\n')
}
