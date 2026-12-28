// Syncs the published GitHub releases used as the build-time fallback snapshot for the
// download and release-history pages. The pages themselves also refresh from the GitHub
// API at runtime; this script only guarantees the static build always ships with a
// complete, ordered list of releases even when the API is unreachable or rate limited.
//
// Synced fields per release: version, tagName, title, publishedAt, prerelease, htmlUrl,
// notes (release body), assets[{ name, size, downloadUrl, sha256 }].
//
// Usage: node scripts/sync-downloads.mjs
// Env:   GITHUB_TOKEN (optional, avoids the unauthenticated 60 req/h rate limit)
import { existsSync, readFileSync, writeFileSync, mkdirSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..')
const outPath = resolve(root, 'docs/.vitepress/theme/components/releasesFallback.json')
const API = 'https://api.github.com/repos/CGG888/SrcBox/releases?per_page=100'
const MAX_PAGES = 10

function normalizeSha256(value) {
  if (typeof value !== 'string') return ''
  const raw = value.trim().toLowerCase()
  const hex = raw.startsWith('sha256:') ? raw.slice(7) : raw
  return /^[0-9a-f]{64}$/.test(hex) ? hex : ''
}

function normalizeVersion(tag) {
  if (typeof tag !== 'string') return null
  const version = tag.trim().replace(/^v/i, '')
  return /^\d+(?:\.\d+){1,3}(?:[-+][0-9A-Za-z.-]+)?$/.test(version) ? version : null
}

function normalizeRelease(raw) {
  if (!raw || raw.draft) return null
  const tagName = typeof raw.tag_name === 'string' ? raw.tag_name.trim() : ''
  const version = normalizeVersion(tagName)
  if (!version) return null
  const assets = Array.isArray(raw.assets)
    ? raw.assets
        .filter((asset) => asset && typeof asset.name === 'string')
        .map((asset) => ({
          name: asset.name,
          size: Number(asset.size) || 0,
          downloadUrl: typeof asset.browser_download_url === 'string' ? asset.browser_download_url : '',
          sha256: normalizeSha256(asset.digest ?? asset.sha256),
        }))
    : []
  return {
    version,
    tagName,
    title: typeof raw.name === 'string' && raw.name.trim() ? raw.name.trim() : `SrcBox v${version}`,
    publishedAt: raw.published_at || raw.created_at || '',
    prerelease: Boolean(raw.prerelease),
    htmlUrl: typeof raw.html_url === 'string' ? raw.html_url : `https://github.com/CGG888/SrcBox/releases/tag/${tagName}`,
    notes: typeof raw.body === 'string' ? raw.body : '',
    assets,
  }
}

function compareVersions(a, b) {
  const parse = (value) =>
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

function sortReleases(list) {
  return list.sort((a, b) => {
    const byVersion = compareVersions(b.version, a.version)
    if (byVersion !== 0) return byVersion
    return String(b.publishedAt).localeCompare(String(a.publishedAt))
  })
}

async function fetchPage(page, token) {
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), 15000)
  try {
    const response = await fetch(`${API}&page=${page}`, {
      signal: controller.signal,
      headers: {
        Accept: 'application/vnd.github+json',
        'User-Agent': 'SrcBox-docs-sync',
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
      },
    })
    if (!response.ok) throw new Error(`GitHub API ${response.status}`)
    const data = await response.json()
    if (!Array.isArray(data)) throw new Error('Unexpected releases payload')
    return data
  } finally {
    clearTimeout(timer)
  }
}

async function main() {
  const token = process.env.GITHUB_TOKEN || ''
  try {
    const raw = []
    for (let page = 1; page <= MAX_PAGES; page++) {
      const batch = await fetchPage(page, token)
      raw.push(...batch)
      if (batch.length < 100) break
    }
    const releases = sortReleases(raw.map(normalizeRelease).filter(Boolean))
    if (releases.length === 0) throw new Error('No releases parsed')
    mkdirSync(dirname(outPath), { recursive: true })
    writeFileSync(outPath, JSON.stringify({ syncedAt: new Date().toISOString(), releases }), 'utf8')
    console.log(`[downloads] synced ${releases.length} releases -> ${outPath}`)
  } catch (error) {
    if (existsSync(outPath)) {
      console.warn(`[downloads] sync failed (${error.message}); keeping existing fallback snapshot`)
      return
    }
    // Last resort: keep the build working with the current app version only.
    let version = '0.0.0'
    try {
      const csproj = readFileSync(resolve(root, 'LibmpvIptvClient.csproj'), 'utf8')
      version = csproj.match(/<Version>([^<]+)<\/Version>/)?.[1]?.trim() || version
    } catch { /* ignore */ }
    const fallback = {
      version,
      tagName: `v${version}`,
      title: `SrcBox v${version}`,
      publishedAt: '',
      prerelease: false,
      htmlUrl: `https://github.com/CGG888/SrcBox/releases/tag/v${version}`,
      notes: '',
      assets: [
        { name: `SrcBox_Setup_v${version}.exe`, size: 0, downloadUrl: `https://github.com/CGG888/SrcBox/releases/download/v${version}/SrcBox_Setup_v${version}.exe` },
        { name: `SrcBox-v${version}.zip`, size: 0, downloadUrl: `https://github.com/CGG888/SrcBox/releases/download/v${version}/SrcBox-v${version}.zip` },
      ],
    }
    mkdirSync(dirname(outPath), { recursive: true })
    writeFileSync(outPath, JSON.stringify({ syncedAt: new Date().toISOString(), releases: [fallback] }), 'utf8')
    console.warn(`[downloads] sync failed (${error.message}); wrote minimal fallback for v${version}`)
  }
}

main()
