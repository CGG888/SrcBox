<script setup lang="ts">
import { computed } from 'vue'
import { useData } from 'vitepress'
import UiIcon from './UiIcon.vue'

const { lang } = useData()

const labels: Record<string, string> = {
  zh: '下载应用',
  'zh-TW': '下載應用',
  en: 'Download',
  ru: 'Скачать'
}

const href = computed(() => {
  const code = (lang.value || 'en').toLowerCase()
  if (code === 'zh-tw' || code.startsWith('zh-tw-')) return '/zh-TW/download/'
  if (code === 'zh' || code.startsWith('zh-')) return '/download/'
  if (code === 'ru' || code.startsWith('ru-')) return '/ru/download/'
  return '/en/download/'
})

const label = computed(() => {
  const code = (lang.value || 'en').toLowerCase()
  if (code === 'zh-tw' || code.startsWith('zh-tw-')) return labels['zh-TW']
  if (code === 'zh' || code.startsWith('zh-')) return labels.zh
  if (code === 'ru' || code.startsWith('ru-')) return labels.ru
  return labels.en
})
</script>

<template>
  <a
    class="sb-nav-download"
    :href="href"
  >
    <UiIcon name="download" :size="17" :stroke-width="2" />
    <span>{{ label }}</span>
  </a>
</template>

<style scoped>
.sb-nav-download {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  height: 38px;
  margin-left: 16px;
  padding: 0 15px 0 13px;
  border: 1px solid rgba(188, 255, 243, 0.5);
  border-radius: 10px;
  color: #05231f !important;
  background: linear-gradient(135deg, #a5f4e0 0%, #78e5d4 100%);
  box-shadow: 0 8px 22px -8px rgba(100, 226, 204, 0.52), inset 0 1px 0 rgba(255, 255, 255, 0.48);
  font-size: 13.5px;
  font-weight: 700;
  line-height: 1;
  letter-spacing: 0.015em;
  white-space: nowrap;
  text-decoration: none !important;
  transition: transform 0.22s ease, box-shadow 0.22s ease, filter 0.22s ease;
}

.sb-nav-download:hover {
  color: #031c18 !important;
  filter: brightness(1.045);
  box-shadow: 0 12px 26px -8px rgba(100, 226, 204, 0.62), inset 0 1px 0 rgba(255, 255, 255, 0.56);
  transform: translateY(-1px);
}

.sb-nav-download:active {
  transform: translateY(0);
}

@media (max-width: 960px) {
  .sb-nav-download {
    display: none;
  }
}
</style>
