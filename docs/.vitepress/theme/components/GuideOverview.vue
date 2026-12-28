<script setup lang="ts">
import { computed } from 'vue'
import UiIcon from './UiIcon.vue'
import type { HomeLocale } from './homeCopy'
import { getGuideCopy, guideHref, downloadHref } from './guideCopy'

const props = withDefaults(defineProps<{ locale?: HomeLocale }>(), { locale: 'zh' })
const copy = computed(() => getGuideCopy(props.locale))
const downloadLink = computed(() => downloadHref(props.locale))
const featuresLink = computed(() => guideHref(props.locale, 'features'))

function stepHref(stepLink: string): string {
  return stepLink ? guideHref(props.locale, stepLink) : downloadLink.value
}
function resourceHref(href: string): string {
  return guideHref(props.locale, href)
}
function isExternal(href: string): boolean {
  return /^https?:\/\//.test(href)
}
</script>

<template>
  <div class="guide-page">
    <!-- Hero -->
    <section class="guide-hero">
      <div class="guide-hero-glow" aria-hidden="true"></div>
      <div class="sb-container">
        <p class="sb-eyebrow guide-eyebrow">
          <span class="sb-eyebrow-dash"></span>
          {{ copy.hero.eyebrow }}
        </p>
        <h1 class="guide-title">
          <span>{{ copy.hero.titleA }}</span>
          <span class="guide-title-glow">{{ copy.hero.titleB }}</span>
        </h1>
        <p class="guide-lead">{{ copy.hero.lead }}</p>

        <div class="guide-actions">
          <a class="sb-button sb-button--primary" :href="downloadLink">
            <UiIcon name="download" :size="19" />
            <span>{{ copy.hero.primary }}</span>
          </a>
          <a class="sb-button sb-button--secondary" :href="featuresLink">
            <span>{{ copy.hero.secondary }}</span>
            <UiIcon name="arrow-right" :size="17" />
          </a>
        </div>

        <div class="guide-meta">
          <span v-for="item in copy.hero.meta" :key="item" class="guide-meta-chip">
            <span class="meta-dot" aria-hidden="true"></span>{{ item }}
          </span>
        </div>
      </div>
    </section>

    <!-- Quick start -->
    <section class="guide-section guide-start">
      <div class="sb-container">
        <header class="sb-section-head">
          <div class="sb-heading">
            <p class="sb-eyebrow"><span class="sb-eyebrow-dash"></span>{{ copy.startEyebrow }}</p>
            <h2 class="sb-title">{{ copy.startTitle }}</h2>
          </div>
          <p class="sb-lead">{{ copy.startLead }}</p>
        </header>

        <ol class="guide-steps">
          <li v-for="step in copy.steps" :key="step.label" class="guide-step">
            <div class="step-top">
              <span class="step-icon"><UiIcon :name="step.icon" :size="22" /></span>
              <span class="step-number" aria-hidden="true">{{ step.label }}</span>
            </div>
            <h3>{{ step.title }}</h3>
            <p>{{ step.description }}</p>
            <a class="sb-text-link step-link" :href="stepHref(step.link)">
              <span>{{ step.linkText }}</span>
              <UiIcon name="arrow-right" :size="15" />
            </a>
          </li>
        </ol>
      </div>
    </section>

    <!-- Feature guide -->
    <section class="guide-section guide-features">
      <div class="sb-container">
        <header class="sb-section-head">
          <div class="sb-heading">
            <p class="sb-eyebrow"><span class="sb-eyebrow-dash"></span>{{ copy.featuresEyebrow }}</p>
            <h2 class="sb-title">{{ copy.featuresTitle }}</h2>
          </div>
          <p class="sb-lead">{{ copy.featuresLead }}</p>
        </header>

        <div class="guide-grid">
          <article
            v-for="feature in copy.features"
            :key="feature.title"
            class="guide-card"
            :class="`accent-${feature.accent}`"
          >
            <div class="card-head">
              <span class="card-icon"><UiIcon :name="feature.icon" :size="23" :stroke-width="1.7" /></span>
              <div class="card-title-wrap">
                <h3>{{ feature.title }}</h3>
                <span class="card-tag">{{ feature.tag }}</span>
              </div>
            </div>

            <dl class="card-body">
              <div class="card-row">
                <dt>{{ copy.labels.purpose }}</dt>
                <dd>{{ feature.purpose }}</dd>
              </div>
              <div class="card-row">
                <dt>{{ copy.labels.usage }}</dt>
                <dd>{{ feature.usage }}</dd>
              </div>
              <div class="card-row card-row--note">
                <dt>{{ copy.labels.note }}</dt>
                <dd>{{ feature.note }}</dd>
              </div>
            </dl>

            <a class="sb-text-link card-link" :href="guideHref(locale, feature.link)">
              <span>{{ feature.linkText }}</span>
              <UiIcon name="arrow-right" :size="15" />
            </a>
          </article>
        </div>
      </div>
    </section>

    <!-- Resources + notice -->
    <section class="guide-section guide-resources">
      <div class="sb-container">
        <h2 class="resources-title">{{ copy.resourcesTitle }}</h2>
        <div class="resources-grid">
          <a
            v-for="item in copy.resources"
            :key="item.title"
            class="resource-card"
            :href="resourceHref(item.href)"
            :target="isExternal(item.href) ? '_blank' : undefined"
            :rel="isExternal(item.href) ? 'noopener noreferrer' : undefined"
          >
            <span class="resource-icon"><UiIcon :name="item.icon" :size="19" /></span>
            <span class="resource-copy">
              <strong>{{ item.title }}</strong>
              <small>{{ item.description }}</small>
            </span>
            <UiIcon name="arrow-up-right" :size="14" class="resource-arrow" />
          </a>
        </div>

        <div class="guide-notice">
          <span class="notice-icon"><UiIcon name="shield" :size="20" /></span>
          <div>
            <strong>{{ copy.noticeTitle }}</strong>
            <p>{{ copy.notice }}</p>
          </div>
        </div>
      </div>
    </section>
  </div>
</template>

<style scoped>
.guide-page {
  position: relative;
  isolation: isolate;
  overflow-x: clip;
  background:
    radial-gradient(ellipse 50% 32% at 84% 4%, rgba(45, 212, 191, 0.1), transparent 70%),
    radial-gradient(ellipse 42% 34% at 6% 18%, rgba(99, 102, 241, 0.1), transparent 74%),
    #050a13;
}

/* Hero */
.guide-hero {
  position: relative;
  padding: 74px 0 58px;
  overflow: hidden;
  border-bottom: 1px solid var(--sb-border);
  background:
    radial-gradient(ellipse 44% 62% at 86% 18%, rgba(45, 212, 191, 0.13), transparent 68%),
    radial-gradient(ellipse 38% 58% at 4% 0%, rgba(56, 189, 248, 0.08), transparent 74%),
    linear-gradient(180deg, #060c18 0%, #050a13 100%);
}
.guide-hero-glow {
  position: absolute;
  top: -180px;
  right: -120px;
  width: 520px;
  height: 520px;
  border-radius: 50%;
  background: radial-gradient(circle, rgba(130, 234, 214, 0.12), transparent 68%);
  filter: blur(12px);
  pointer-events: none;
}
.guide-eyebrow { margin-bottom: 14px; }
.guide-title {
  display: flex;
  flex-direction: column;
  gap: 4px;
  margin: 0;
  color: #f1f6ff;
  font-size: clamp(34px, 4.2vw, 56px);
  font-weight: 780;
  line-height: 1.18;
  letter-spacing: -0.035em;
  text-wrap: balance;
}
.guide-title-glow {
  background: var(--sb-title-gradient);
  -webkit-background-clip: text;
  background-clip: text;
  color: transparent;
}
.guide-lead {
  max-width: 720px;
  margin: 20px 0 0;
  color: #9cb1c9;
  font-size: 16px;
  line-height: 1.9;
}
.guide-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  margin-top: 28px;
}
.guide-meta {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 10px;
  margin-top: 28px;
}
.guide-meta-chip {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  padding: 6px 12px;
  border: 1px solid var(--sb-border);
  border-radius: 999px;
  background: rgba(11, 22, 38, 0.72);
  color: #a9bcd3;
  font-size: 12.5px;
  font-weight: 600;
}
.meta-dot {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: #82ead6;
  box-shadow: 0 0 8px rgba(130, 234, 214, 0.7);
}

/* Sections */
.guide-section {
  position: relative;
  padding: 84px 0;
}
.guide-start { padding-bottom: 64px; }
.guide-features { padding-top: 64px; }

/* Steps */
.guide-steps {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 18px;
  margin: 0;
  padding: 0;
  list-style: none;
}
.guide-step {
  display: flex;
  flex-direction: column;
  min-width: 0;
  padding: 24px 22px 22px;
  border: 1px solid var(--sb-border);
  border-radius: 20px;
  background:
    radial-gradient(ellipse 80% 60% at 0% 0%, rgba(126, 239, 213, 0.06), transparent 66%),
    linear-gradient(155deg, rgba(13, 28, 46, 0.78), rgba(8, 17, 30, 0.92));
  box-shadow: 0 22px 44px -34px rgba(0, 0, 0, 0.85);
  transition: transform 0.3s ease, border-color 0.3s ease;
}
.guide-step:hover {
  transform: translateY(-3px);
  border-color: rgba(126, 239, 213, 0.3);
}
.step-top {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 14px;
}
.step-icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 42px;
  height: 42px;
  border-radius: 12px;
  border: 1px solid rgba(130, 234, 214, 0.22);
  background: rgba(130, 234, 214, 0.08);
  color: #8cebd9;
}
.step-number {
  color: rgba(165, 185, 208, 0.5);
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
  font-weight: 700;
  letter-spacing: 0.08em;
}
.guide-step h3 {
  margin: 0 0 8px;
  color: #edf5ff;
  font-size: 16px;
  font-weight: 720;
  letter-spacing: -0.01em;
}
.guide-step p {
  flex: 1;
  margin: 0 0 14px;
  color: #92a8c1;
  font-size: 13.5px;
  line-height: 1.8;
}
.step-link { font-size: 13px; }

/* Feature cards */
.guide-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 20px;
}
.guide-card {
  --accent: #7eefd5;
  --accent-rgb: 126, 239, 213;
  position: relative;
  isolation: isolate;
  display: flex;
  flex-direction: column;
  min-width: 0;
  padding: 26px 26px 22px;
  overflow: hidden;
  border: 1px solid var(--sb-border);
  border-radius: 22px;
  background:
    radial-gradient(ellipse 85% 60% at 0% 0%, rgba(var(--accent-rgb), 0.075), transparent 66%),
    linear-gradient(155deg, rgba(13, 28, 46, 0.82), rgba(8, 17, 30, 0.92));
  box-shadow:
    0 26px 50px -36px rgba(0, 0, 0, 0.85),
    inset 0 1px 0 rgba(255, 255, 255, 0.035);
  transition: transform 0.32s cubic-bezier(0.2, 0.8, 0.2, 1), border-color 0.3s ease, box-shadow 0.3s ease;
}
.guide-card::after {
  content: '';
  position: absolute;
  top: 0;
  left: 26px;
  width: 54px;
  height: 1px;
  background: linear-gradient(90deg, rgba(var(--accent-rgb), 0.85), transparent);
  opacity: 0.6;
  transition: width 0.4s ease, opacity 0.4s ease;
}
.guide-card:hover {
  transform: translateY(-3px);
  border-color: rgba(var(--accent-rgb), 0.32);
  box-shadow:
    0 32px 56px -36px rgba(0, 0, 0, 0.92),
    0 0 44px -22px rgba(var(--accent-rgb), 0.4),
    inset 0 1px 0 rgba(255, 255, 255, 0.05);
}
.guide-card:hover::after { width: 116px; opacity: 1; }
.accent-sky { --accent: #7ccbff; --accent-rgb: 124, 203, 255; }
.accent-violet { --accent: #b4a7ff; --accent-rgb: 180, 167, 255; }
.accent-rose { --accent: #ff9ab6; --accent-rgb: 255, 154, 182; }

.card-head {
  display: flex;
  align-items: center;
  gap: 13px;
  margin-bottom: 16px;
}
.card-icon {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: center;
  width: 44px;
  height: 44px;
  border-radius: 13px;
  border: 1px solid rgba(var(--accent-rgb), 0.24);
  background: rgba(var(--accent-rgb), 0.09);
  color: var(--accent);
}
.card-title-wrap {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 10px;
  min-width: 0;
}
.card-title-wrap h3 {
  margin: 0;
  color: #f0f6ff;
  font-size: 17px;
  font-weight: 740;
  letter-spacing: -0.012em;
}
.card-tag {
  padding: 2px 8px;
  border-radius: 999px;
  border: 1px solid rgba(var(--accent-rgb), 0.22);
  background: rgba(var(--accent-rgb), 0.08);
  color: var(--accent);
  font-size: 10.5px;
  font-weight: 700;
  white-space: nowrap;
}
.card-body {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin: 0 0 18px;
}
.card-row {
  display: grid;
  grid-template-columns: 74px minmax(0, 1fr);
  gap: 10px;
  align-items: start;
}
.card-row dt {
  margin: 0;
  padding-top: 1px;
  color: #8aa1bc;
  font-size: 12px;
  font-weight: 750;
  letter-spacing: 0.02em;
}
.card-row dd {
  margin: 0;
  color: #b8c9dd;
  font-size: 13.5px;
  line-height: 1.78;
}
.card-row--note dd {
  color: #cdb88f;
}
.card-row--note dt {
  color: #c8a66c;
}
.card-link {
  margin-top: auto;
  font-size: 13px;
}

/* Resources */
.guide-resources { padding-top: 24px; padding-bottom: 96px; }
.resources-title {
  margin: 0 0 20px;
  color: #eef5ff;
  font-size: 22px;
  font-weight: 740;
  letter-spacing: -0.02em;
}
.resources-grid {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 12px;
}
.resource-card {
  display: flex;
  align-items: center;
  gap: 12px;
  min-width: 0;
  padding: 14px 16px;
  border: 1px solid var(--sb-border);
  border-radius: 15px;
  background: rgba(11, 22, 38, 0.66);
  color: inherit;
  text-decoration: none !important;
  transition: border-color 0.22s ease, background 0.22s ease, transform 0.22s ease;
}
.resource-card:hover {
  transform: translateY(-2px);
  border-color: rgba(130, 234, 214, 0.32);
  background: rgba(15, 30, 49, 0.86);
}
.resource-icon {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: center;
  width: 36px;
  height: 36px;
  border-radius: 10px;
  border: 1px solid rgba(130, 234, 214, 0.18);
  background: rgba(130, 234, 214, 0.07);
  color: #8cebd9;
}
.resource-copy {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}
.resource-copy strong {
  color: #e9f2fd;
  font-size: 13.5px;
  font-weight: 700;
}
.resource-copy small {
  overflow: hidden;
  color: #8fa6c0;
  font-size: 12px;
  white-space: nowrap;
  text-overflow: ellipsis;
}
.resource-arrow {
  flex: none;
  margin-left: auto;
  color: #7388a2;
}

.guide-notice {
  display: flex;
  gap: 13px;
  margin-top: 30px;
  padding: 18px 20px;
  border: 1px solid rgba(244, 207, 145, 0.18);
  border-radius: 16px;
  background: rgba(244, 207, 145, 0.045);
}
.notice-icon {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: center;
  width: 34px;
  height: 34px;
  border-radius: 10px;
  background: rgba(244, 207, 145, 0.1);
  color: #f1c986;
}
.guide-notice strong {
  display: block;
  margin-bottom: 4px;
  color: #f1d9ad;
  font-size: 13.5px;
  font-weight: 750;
}
.guide-notice p {
  margin: 0;
  color: #b9a98d;
  font-size: 13px;
  line-height: 1.8;
}

/* Responsive */
@media (max-width: 1080px) {
  .guide-steps { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  .resources-grid { grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
@media (max-width: 900px) {
  .guide-grid { grid-template-columns: minmax(0, 1fr); }
  .guide-hero { padding: 56px 0 44px; }
  .guide-section { padding: 64px 0; }
  .guide-features { padding-top: 48px; }
}
@media (max-width: 640px) {
  .guide-hero { padding: 44px 0 36px; }
  .guide-lead { font-size: 14.5px; line-height: 1.85; margin-top: 16px; }
  .guide-actions { margin-top: 22px; }
  .guide-actions .sb-button { flex: 1 1 auto; justify-content: center; }
  .guide-meta { margin-top: 20px; gap: 7px; }
  .guide-meta-chip { padding: 5px 10px; font-size: 12px; }
  .guide-section { padding: 54px 0; }
  .guide-start { padding-bottom: 40px; }
  .guide-features { padding-top: 40px; }
  .guide-steps { grid-template-columns: minmax(0, 1fr); gap: 12px; }
  .guide-step { padding: 20px 18px 18px; border-radius: 17px; }
  .guide-card { padding: 20px 18px 18px; border-radius: 18px; }
  .card-row { grid-template-columns: 64px minmax(0, 1fr); gap: 8px; }
  .card-row dd { font-size: 13px; line-height: 1.75; }
  .resources-grid { grid-template-columns: minmax(0, 1fr); }
  .guide-resources { padding-top: 8px; padding-bottom: 64px; }
  .guide-notice { padding: 15px 16px; }
}
</style>
