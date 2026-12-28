<script setup lang="ts">
import { computed } from 'vue'
import UiIcon from './UiIcon.vue'
import { getHomeCopy, LINKS, downloadHref, type HomeLocale } from './homeCopy'
import { useLatestVersion } from './latestVersion'

const props = withDefaults(defineProps<{ locale?: HomeLocale }>(), { locale: 'zh' })
const version = useLatestVersion()
const copy = computed(() => getHomeCopy(props.locale, version.value))
const downloadLink = computed(() => downloadHref(props.locale))

function isExternal(href: string) {
  return /^https?:\/\//.test(href)
}
</script>

<template>
  <section id="start" class="sb-section start-section">
    <div class="sb-container">
      <header class="sb-section-head">
        <div class="sb-heading">
          <p class="sb-eyebrow"><span class="sb-eyebrow-dash"></span>{{ copy.start.eyebrow }}</p>
          <h2 class="sb-title">{{ copy.start.title }}</h2>
        </div>
        <p class="sb-lead">{{ copy.start.lead }}</p>
      </header>

      <ol class="steps-list">
        <li
          v-for="(step, index) in copy.start.steps"
          :key="step.label"
          class="step-card"
          :class="`step-${index + 1}`"
        >
          <div class="step-head">
            <span class="step-icon"><UiIcon :name="step.icon" :size="24" :stroke-width="1.7" /></span>
            <span class="step-number" aria-hidden="true">{{ step.label }}</span>
          </div>
          <h3>{{ step.title }}</h3>
          <p>{{ step.description }}</p>
          <a
            class="sb-text-link step-link"
            :href="step.href"
            :target="isExternal(step.href) ? '_blank' : undefined"
            :rel="isExternal(step.href) ? 'noopener noreferrer' : undefined"
          >
            <span>{{ step.linkText }}</span>
            <UiIcon :name="isExternal(step.href) ? 'arrow-up-right' : 'arrow-right'" :size="15" />
          </a>
        </li>
      </ol>

      <div class="resources-panel">
        <h3 class="resources-title">{{ copy.start.resourcesTitle }}</h3>
        <div class="resources-grid">
          <a
            v-for="resource in copy.start.resources"
            :key="resource.title"
            class="resource-link"
            :href="resource.href"
            :target="resource.external ? '_blank' : undefined"
            :rel="resource.external ? 'noopener noreferrer' : undefined"
          >
            <span class="resource-icon"><UiIcon :name="resource.icon" :size="19" /></span>
            <span class="resource-copy">
              <strong>
                {{ resource.title }}
                <UiIcon v-if="resource.external" name="arrow-up-right" :size="13" />
              </strong>
              <small>{{ resource.description }}</small>
            </span>
          </a>
        </div>
      </div>

      <div class="start-cta">
        <div class="cta-rings cta-rings-left" aria-hidden="true"></div>
        <div class="cta-rings cta-rings-right" aria-hidden="true"></div>
        <div class="cta-inner">
          <p class="cta-eyebrow"><span></span>{{ copy.start.cta.eyebrow }}</p>
          <h2>{{ copy.start.cta.title }}</h2>
          <p class="cta-lead">{{ copy.start.cta.lead }}</p>
          <div class="cta-actions">
            <a
              class="sb-button sb-button--primary"
              :href="downloadLink"
            >
              <UiIcon name="download" :size="20" />
              <span>{{ copy.start.cta.primary }}</span>
            </a>
            <a
              class="sb-button sb-button--secondary"
              :href="LINKS.repository"
              target="_blank"
              rel="noopener noreferrer"
            >
              <UiIcon name="github" :size="19" />
              <span>{{ copy.start.cta.secondary }}</span>
            </a>
          </div>
          <p class="cta-note">{{ copy.start.cta.note }}</p>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.start-section {
  position: relative;
  padding-bottom: 24px;
}

.steps-list {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 20px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.step-card {
  --step-accent: #7fecd7;
  --step-accent-rgb: 127, 236, 215;
  position: relative;
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  min-width: 0;
  padding: 28px 28px 27px;
  border: 1px solid var(--sb-border);
  border-radius: 22px;
  background:
    radial-gradient(ellipse 80% 60% at 0% 0%, rgba(var(--step-accent-rgb), 0.07), transparent 64%),
    linear-gradient(155deg, rgba(13, 28, 46, 0.76), rgba(8, 17, 30, 0.9));
  box-shadow:
    0 26px 52px -38px rgba(0, 0, 0, 0.85),
    inset 0 1px 0 rgba(255, 255, 255, 0.035);
  transition: transform 0.35s cubic-bezier(0.2, 0.8, 0.2, 1), border-color 0.35s ease;
}

.step-card:hover {
  transform: translateY(-4px);
  border-color: rgba(var(--step-accent-rgb), 0.3);
}

.step-2 {
  --step-accent: #81ceff;
  --step-accent-rgb: 129, 206, 255;
}

.step-3 {
  --step-accent: #b6a8ff;
  --step-accent-rgb: 182, 168, 255;
}

.step-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 16px;
  width: 100%;
}

.step-icon {
  display: grid;
  place-items: center;
  width: 50px;
  height: 50px;
  border: 1px solid rgba(var(--step-accent-rgb), 0.19);
  border-radius: 14px;
  color: var(--step-accent);
  background: rgba(var(--step-accent-rgb), 0.09);
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.07);
}

.step-number {
  color: rgba(162, 188, 224, 0.25);
  font-family: var(--vp-font-family-mono);
  font-size: 34px;
  font-weight: 600;
  line-height: 1.15;
  letter-spacing: -0.04em;
}

.step-card h3 {
  margin: 24px 0 0;
  color: #eff5ff;
  font-size: 21px;
  font-weight: 700;
  line-height: 1.45;
  letter-spacing: -0.01em;
}

.step-card p {
  margin: 11px 0 0;
  color: #9eb2ca;
  font-size: 14.5px;
  line-height: 1.9;
}

.step-link {
  margin-top: auto;
  padding-top: 24px;
}

.step-card :deep(.sb-text-link) {
  color: var(--step-accent);
}

.resources-panel {
  display: flex;
  align-items: center;
  gap: 24px;
  margin-top: 24px;
  padding: 21px 22px 21px 28px;
  border: 1px solid rgba(143, 177, 221, 0.12);
  border-radius: 20px;
  background: rgba(10, 22, 38, 0.52);
}

.resources-title {
  flex: none;
  margin: 0;
  color: #dbe8f8;
  font-size: 16px;
  font-weight: 650;
  line-height: 1.5;
  letter-spacing: 0.005em;
  white-space: nowrap;
}

.resources-grid {
  display: grid;
  flex: 1;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 4px;
  min-width: 0;
}

.resource-link {
  display: flex;
  align-items: center;
  gap: 11px;
  min-width: 0;
  padding: 9px 10px;
  border-radius: 12px;
  text-decoration: none;
  transition: background-color 0.24s ease;
}

.resource-link:hover {
  background: rgba(126, 240, 209, 0.06);
}

.resource-link:focus-visible {
  outline: 2px solid var(--sb-mint);
  outline-offset: 2px;
}

.resource-icon {
  display: grid;
  place-items: center;
  flex: none;
  width: 36px;
  height: 36px;
  border: 1px solid rgba(126, 240, 209, 0.12);
  border-radius: 10px;
  color: #86e9d6;
  background: rgba(126, 240, 209, 0.065);
  transition: color 0.24s ease, border-color 0.24s ease, background-color 0.24s ease;
}

.resource-link:hover .resource-icon {
  color: #b8fff1;
  border-color: rgba(126, 240, 209, 0.28);
  background: rgba(126, 240, 209, 0.1);
}

.resource-copy {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  min-width: 0;
  line-height: 1.4;
}

.resource-copy strong {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  color: #d9e7f8;
  font-size: 14px;
  font-weight: 650;
  transition: color 0.24s ease;
}

.resource-link:hover .resource-copy strong {
  color: #f3fbff;
}

.resource-copy strong :deep(.ui-icon) {
  color: #7e98b4;
}

.resource-copy small {
  margin-top: 4px;
  color: #839ab4;
  font-size: 13px;
  line-height: 1.5;
}

.start-cta {
  position: relative;
  isolation: isolate;
  overflow: hidden;
  margin-top: 76px;
  border: 1px solid rgba(142, 186, 232, 0.19);
  border-radius: 30px;
  background:
    radial-gradient(ellipse 48% 110% at 50% 120%, rgba(84, 140, 255, 0.25), transparent 72%),
    radial-gradient(ellipse 42% 90% at 8% 0%, rgba(67, 211, 191, 0.19), transparent 68%),
    radial-gradient(ellipse 36% 80% at 100% 10%, rgba(147, 133, 255, 0.13), transparent 70%),
    linear-gradient(140deg, #0c2133 0%, #09192b 48%, #0a1529 100%);
  box-shadow:
    0 44px 90px -48px rgba(0, 0, 0, 0.9),
    inset 0 1px 0 rgba(255, 255, 255, 0.075);
}

.cta-rings {
  position: absolute;
  z-index: -1;
  width: 380px;
  height: 380px;
  border-radius: 50%;
  border: 1px solid rgba(126, 240, 209, 0.15);
  box-shadow:
    0 0 0 42px rgba(126, 240, 209, 0.03),
    0 0 0 43px rgba(126, 240, 209, 0.075),
    0 0 0 96px rgba(126, 240, 209, 0.02),
    0 0 0 97px rgba(126, 240, 209, 0.05),
    0 0 0 156px rgba(126, 240, 209, 0.018),
    0 0 0 157px rgba(126, 240, 209, 0.035);
  pointer-events: none;
}

.cta-rings-left {
  top: -98px;
  left: -128px;
}

.cta-rings-right {
  right: -138px;
  bottom: -178px;
  border-color: rgba(160, 153, 255, 0.16);
  box-shadow:
    0 0 0 42px rgba(160, 153, 255, 0.03),
    0 0 0 43px rgba(160, 153, 255, 0.075),
    0 0 0 96px rgba(160, 153, 255, 0.02),
    0 0 0 97px rgba(160, 153, 255, 0.05),
    0 0 0 156px rgba(160, 153, 255, 0.018),
    0 0 0 157px rgba(160, 153, 255, 0.035);
}

.cta-inner {
  display: flex;
  flex-direction: column;
  align-items: center;
  padding: 72px 32px 62px;
  text-align: center;
}

.cta-eyebrow {
  display: inline-flex;
  align-items: center;
  gap: 10px;
  margin: 0;
  color: #8ff0db;
  font-size: 13.5px;
  font-weight: 650;
  line-height: 1.5;
  letter-spacing: 0.09em;
}

.cta-eyebrow span {
  width: 22px;
  height: 1px;
  background: linear-gradient(90deg, transparent, #88ecd7);
}

.start-cta h2 {
  max-width: 820px;
  margin: 17px 0 0;
  color: #f4f8ff;
  font-size: clamp(32px, 4.15vw, 52px);
  font-weight: 800;
  line-height: 1.25;
  letter-spacing: -0.03em;
  text-wrap: balance;
}

.cta-lead {
  max-width: 640px;
  margin: 20px 0 0;
  color: #afc4dc;
  font-size: 16.5px;
  line-height: 1.9;
}

.cta-actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 14px;
  margin-top: 32px;
}

.cta-note {
  margin: 22px 0 0;
  color: #8da5c0;
  font-size: 13px;
  line-height: 1.7;
  letter-spacing: 0.015em;
}

@media (max-width: 1100px) {
  .resources-panel {
    flex-direction: column;
    align-items: stretch;
    gap: 15px;
    padding: 22px 20px;
  }

  .resources-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 4px 10px;
  }

  .resource-link {
    padding: 9px 8px;
  }
}

@media (max-width: 880px) {
  .steps-list {
    grid-template-columns: 1fr;
    gap: 14px;
  }

  .step-card {
    padding: 25px 24px 24px;
  }

  .step-link {
    padding-top: 19px;
  }

  .resources-panel {
    margin-top: 18px;
  }
}

@media (max-width: 560px) {
  .start-section {
    padding-bottom: 12px;
  }

  .step-card {
    padding: 23px 22px 22px;
    border-radius: 19px;
  }

  .step-icon {
    width: 46px;
    height: 46px;
  }

  .step-number {
    font-size: 30px;
  }

  .step-card h3 {
    margin-top: 20px;
    font-size: 20px;
  }

  .step-card p {
    font-size: 14.5px;
    line-height: 1.85;
  }

  .resources-panel {
    padding: 20px 16px;
    border-radius: 18px;
  }

  .resources-title {
    padding-left: 6px;
    font-size: 15px;
  }

  .resources-grid {
    grid-template-columns: 1fr;
    gap: 3px;
  }

  .resource-link {
    gap: 12px;
    padding: 9px 6px;
  }

  .resource-copy strong {
    font-size: 14.5px;
  }

  .resource-copy small {
    font-size: 13px;
  }

  .start-cta {
    margin-top: 54px;
    border-radius: 24px;
  }

  .cta-rings {
    width: 280px;
    height: 280px;
  }

  .cta-rings-left {
    top: -130px;
    left: -140px;
  }

  .cta-rings-right {
    right: -150px;
    bottom: -160px;
  }

  .cta-inner {
    padding: 46px 22px 42px;
  }

  .start-cta h2 {
    margin-top: 14px;
    font-size: clamp(28px, 8.3vw, 38px);
    line-height: 1.3;
  }

  .cta-lead {
    margin-top: 17px;
    font-size: 15px;
    line-height: 1.85;
  }

  .cta-actions {
    flex-direction: column;
    align-items: stretch;
    width: 100%;
    margin-top: 27px;
  }

  .cta-actions :deep(.sb-button) {
    width: 100%;
  }

  .cta-note {
    margin-top: 19px;
    font-size: 13px;
  }
}
</style>
