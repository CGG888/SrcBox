import { readonly, ref } from 'vue'

declare const __SRCBOX_VERSION__: string

export const BUILD_VERSION =
  typeof __SRCBOX_VERSION__ !== 'undefined' && __SRCBOX_VERSION__
    ? __SRCBOX_VERSION__
    : '0.0.0'

const latestVersion = ref(BUILD_VERSION)
let requested = false

function normalizeVersion(value: unknown): string | null {
  if (typeof value !== 'string') return null
  const version = value.trim().replace(/^v/i, '')
  return /^\d+(?:\.\d+){1,3}(?:[-+][0-9A-Za-z.-]+)?$/.test(version) ? version : null
}

function isNewer(candidate: string, baseline: string): boolean {
  const parse = (value: string) =>
    value.split(/[-+]/)[0].split('.').slice(0, 3).map((part) => Number(part) || 0)
  const a = parse(candidate)
  const b = parse(baseline)
  for (let i = 0; i < 3; i++) {
    if (a[i] !== b[i]) return a[i] > b[i]
  }
  return false
}

/**
 * Refreshes the displayed version from the latest GitHub release at runtime.
 * Falls back to the version injected from LibmpvIptvClient.csproj at build time.
 */
export function refreshLatestVersion(): void {
  if (requested || typeof window === 'undefined') return
  requested = true
  fetch('https://api.github.com/repos/CGG888/SrcBox/releases/latest', {
    headers: { Accept: 'application/vnd.github+json' },
  })
    .then((response) => (response.ok ? response.json() : Promise.reject(new Error(String(response.status)))))
    .then((release: unknown) => {
      const tagName = typeof release === 'object' && release !== null
        ? (release as { tag_name?: unknown }).tag_name
        : undefined
      const version = normalizeVersion(tagName)
      if (version && isNewer(version, latestVersion.value)) {
        latestVersion.value = version
      }
    })
    .catch(() => {
      // Keep the build-time version when GitHub is unreachable or rate-limited.
    })
}

export function useLatestVersion() {
  refreshLatestVersion()
  return readonly(latestVersion)
}

export function releaseNotesUrl(version: string): string {
  return `https://github.com/CGG888/SrcBox/releases/tag/v${version}`
}
