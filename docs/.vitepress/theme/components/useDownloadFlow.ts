import { computed, ref } from 'vue'
import { getDownloadCopy } from './downloadCopy'
import {
  DOWNLOAD_SOURCES,
  resolveDownloadUrl,
  sourceDisplayLabel,
  useDownloadSource,
  type DownloadSourceId,
  type ReleaseAsset,
  type ReleaseInfo,
} from './releases'

export interface DownloadFeedback {
  text: string
  url?: string
  note?: string
  effectiveLabel?: string
}

export function useDownloadFlow(getLocale: () => string) {
  const copy = computed(() => getDownloadCopy(getLocale()))
  const { sourceId, selected, selectSource } = useDownloadSource()

  const pending = ref<{ release: ReleaseInfo; asset: ReleaseAsset } | null>(null)
  const modalOpen = ref(false)
  const modalMode = ref<'download' | 'select'>('download')
  const feedback = ref<DownloadFeedback | null>(null)
  let feedbackTimer: number | undefined

  function showFeedback(next: DownloadFeedback) {
    feedback.value = next
    if (typeof window !== 'undefined') {
      if (feedbackTimer) window.clearTimeout(feedbackTimer)
      feedbackTimer = window.setTimeout(() => {
        feedback.value = null
      }, 12000)
    }
  }

  function requestDownload(release: ReleaseInfo, asset: ReleaseAsset) {
    pending.value = { release, asset }
    modalMode.value = 'download'
    modalOpen.value = true
  }

  function openSourcePicker() {
    pending.value = null
    modalMode.value = 'select'
    modalOpen.value = true
  }

  function closeModal() {
    modalOpen.value = false
  }

  function confirmSource(id: DownloadSourceId) {
    selectSource(id)
    const source = DOWNLOAD_SOURCES.find((item) => item.id === id) || DOWNLOAD_SOURCES[0]
    if (modalMode.value === 'select') {
      modalOpen.value = false
      const label = sourceDisplayLabel(source, copy.value.sourceDirectName)
      showFeedback({ text: copy.value.sourceSaved(label), effectiveLabel: label })
      return
    }
    const target = pending.value
    if (!target) {
      modalOpen.value = false
      return
    }
    const resolved = resolveDownloadUrl(target.release, target.asset, id)
    modalOpen.value = false
    const effective = DOWNLOAD_SOURCES.find((item) => item.id === resolved.effective) || DOWNLOAD_SOURCES[0]
    if (typeof window !== 'undefined') {
      try {
        const link = document.createElement('a')
        link.href = resolved.url
        link.target = '_blank'
        link.rel = 'noopener noreferrer'
        link.download = target.asset.name
        link.style.display = 'none'
        document.body.appendChild(link)
        link.click()
        link.remove()
      } catch {
        window.open(resolved.url, '_blank', 'noopener,noreferrer')
      }
    }
    const effectiveLabel = sourceDisplayLabel(effective, copy.value.sourceDirectName)
    showFeedback({
      text: `${copy.value.downloadingVia} ${effectiveLabel} · ${target.asset.name}`,
      url: resolved.url,
      note: resolved.note,
      effectiveLabel,
    })
  }

  return {
    copy,
    sourceId,
    selected,
    selectSource,
    pending,
    modalOpen,
    modalMode,
    feedback,
    requestDownload,
    openSourcePicker,
    closeModal,
    confirmSource,
  }
}
