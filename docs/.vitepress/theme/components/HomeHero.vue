<script setup lang="ts">
import { computed } from 'vue'
import UiIcon from './UiIcon.vue'
import { getHomeCopy, LINKS, type HomeLocale } from './homeCopy'
import { releaseNotesUrl, useLatestVersion } from './latestVersion'

const props = withDefaults(defineProps<{ locale?: HomeLocale }>(), { locale: 'zh' })
const version = useLatestVersion()
const copy = computed(() => getHomeCopy(props.locale, version.value))
const releaseNotesLink = computed(() => releaseNotesUrl(version.value))
const guideLink = computed(() => (props.locale === 'zh' ? '/guide/' : `/${props.locale}/guide/`))
</script>

<template>
  <section class="hero" :class="`locale-${locale}`">
    <div class="hero-glow" aria-hidden="true"></div>
    <div class="sb-container">
      <div class="hero-grid">
        <div class="hero-copy">
          <a
            class="hero-eyebrow"
            :href="releaseNotesLink"
            target="_blank"
            rel="noopener noreferrer"
          >
            <span class="eyebrow-dot" aria-hidden="true"></span>
            <span>{{ copy.hero.eyebrow }}</span>
            <UiIcon name="arrow-right" :size="15" />
          </a>

          <h1 class="hero-title">
            <span class="title-line">{{ copy.hero.titleA }}</span>
            <span class="title-line title-glow">{{ copy.hero.titleB }}</span>
          </h1>

          <p class="hero-tagline">
            <span v-for="line in copy.hero.tagline" :key="line">{{ line }}</span>
          </p>

          <div class="hero-actions">
            <a
              class="sb-button sb-button--primary"
              :href="LINKS.latestRelease"
              target="_blank"
              rel="noopener noreferrer"
            >
              <UiIcon name="download" :size="20" />
              <span>{{ copy.hero.primary }}</span>
            </a>
            <a class="sb-button sb-button--secondary" :href="guideLink">
              <span>{{ copy.hero.secondary }}</span>
              <UiIcon name="arrow-right" :size="18" />
            </a>
          </div>

          <p class="hero-meta">
            <span v-for="item in copy.hero.meta" :key="item">{{ item }}</span>
          </p>
        </div>

        <div class="hero-visual">
          <div class="visual-stage">
            <svg class="hero-orbits" viewBox="0 0 900 720" fill="none" aria-hidden="true">
              <circle cx="470" cy="360" r="228" stroke="rgba(126,240,209,.13)" />
              <circle cx="470" cy="360" r="324" stroke="rgba(125,184,255,.10)" />
              <circle cx="470" cy="360" r="424" stroke="rgba(161,151,255,.07)" />
              <ellipse
                cx="470"
                cy="360"
                rx="450"
                ry="230"
                stroke="rgba(126,240,209,.07)"
                transform="rotate(-24 470 360)"
              />
            </svg>

            <div class="shot-main">
              <img
                src="/screenshots/demo-catchup.jpg"
                width="1536"
                height="801"
                :alt="copy.hero.caption"
                decoding="async"
                fetchpriority="high"
              />
            </div>

            <div class="shot-float" aria-hidden="true">
              <img
                src="/screenshots/browse-rotate.png"
                width="1441"
                height="972"
                alt=""
                loading="lazy"
                decoding="async"
              />
            </div>

            <div class="float-badge">
              <span class="badge-icon"><UiIcon name="zap" :size="20" /></span>
              <span class="badge-copy">
                <strong>{{ copy.hero.floatTitle }}</strong>
                <small>{{ copy.hero.floatSub }}</small>
              </span>
            </div>
          </div>

          <p class="hero-caption">
            <span class="caption-dot" aria-hidden="true"></span>
            <span>{{ copy.hero.caption }}</span>
          </p>
        </div>
      </div>

      <div class="hero-strip">
        <span class="strip-label">{{ copy.hero.stripLabel }}</span>
        <div class="strip-list">
          <span v-for="item in copy.hero.strip" :key="item.text" class="strip-item">
            <UiIcon :name="item.icon" :size="20" />
            <span>{{ item.text }}</span>
          </span>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.hero {
  position: relative;
  isolation: isolate;
  overflow: hidden;
  padding: 90px 0 0;
  background:
    radial-gradient(ellipse 46% 58% at 82% 32%, rgba(45, 212, 191, 0.13), transparent 68%),
    radial-gradient(ellipse 36% 60% at 100% 56%, rgba(99, 102, 241, 0.16), transparent 72%),
    radial-gradient(ellipse 36% 50% at 4% 6%, rgba(56, 189, 248, 0.08), transparent 74%),
    linear-gradient(180deg, #050a14 0%, #060c18 58%, #050a13 100%);
}

.hero-glow {
  position: absolute;
  inset: 0;
  z-index: -1;
  pointer-events: none;
  background-image: radial-gradient(rgba(148, 190, 255, 0.06) 1px, transparent 1px);
  background-size: 38px 38px;
  mask-image: linear-gradient(180deg, rgba(0, 0, 0, 0.5), transparent 72%);
  -webkit-mask-image: linear-gradient(180deg, rgba(0, 0, 0, 0.5), transparent 72%);
}

.hero-grid {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1.09fr);
  align-items: center;
  gap: 52px;
  min-height: 440px;
}

.hero-copy {
  min-width: 0;
  padding-bottom: 6px;
}

.hero-eyebrow {
  display: inline-flex;
  align-items: center;
  gap: 9px;
  margin: 0 0 26px;
  padding: 0 0 11px;
  border-bottom: 1px solid rgba(157, 185, 220, 0.2);
  color: #c6d5e8;
  font-size: 14px;
  font-weight: 550;
  letter-spacing: 0.02em;
  text-decoration: none;
  transition: color 0.25s ease, border-color 0.25s ease;
}

.hero-eyebrow:hover {
  color: #f2fbff;
  border-color: rgba(126, 240, 209, 0.5);
}

.hero-eyebrow :deep(.ui-icon) {
  color: #8fa9c2;
  transition: transform 0.25s ease, color 0.25s ease;
}

.hero-eyebrow:hover :deep(.ui-icon) {
  color: #8ff0d9;
  transform: translateX(3px);
}

.eyebrow-dot {
  width: 6px;
  height: 6px;
  margin-right: 3px;
  border-radius: 50%;
  background: #82f0d4;
  box-shadow: 0 0 0 4px rgba(130, 240, 212, 0.11), 0 0 14px rgba(130, 240, 212, 0.65);
}

.hero-title {
  margin: 0;
  color: #f3f7ff;
  font-size: clamp(46px, 5vw, 72px);
  font-weight: 800;
  line-height: 1.16;
  letter-spacing: -0.035em;
  text-wrap: balance;
}

.locale-en .hero-title {
  font-size: clamp(36px, 4.7vw, 67px);
  line-height: 1.12;
  letter-spacing: -0.04em;
}

.locale-ru .hero-title {
  font-size: clamp(35px, 3.95vw, 57px);
  line-height: 1.17;
  letter-spacing: -0.025em;
}

.title-line {
  display: block;
}

.title-glow {
  width: fit-content;
  padding-bottom: 0.06em;
  color: #8cebd9;
  background: linear-gradient(100deg, #8ff3d9 0%, #70dff1 37%, #8fc1ff 72%, #b6abff 100%);
  -webkit-background-clip: text;
  background-clip: text;
  -webkit-text-fill-color: transparent;
}

@supports not ((-webkit-background-clip: text) or (background-clip: text)) {
  .title-glow {
    color: #8cebd9;
    -webkit-text-fill-color: currentColor;
  }
}

.hero-tagline {
  margin: 26px 0 0;
  color: #a7b8cf;
  font-size: 17px;
  line-height: 1.85;
  letter-spacing: 0.005em;
}

.hero-tagline span {
  display: block;
  text-wrap: balance;
}

.hero-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 14px;
  margin-top: 34px;
}

.hero-meta {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 0;
  margin: 22px 0 0;
  color: #8fa4be;
  font-size: 13px;
  line-height: 1.6;
  letter-spacing: 0.015em;
}

.hero-meta span {
  display: inline-flex;
  align-items: center;
}

.hero-meta span + span::before {
  content: '';
  width: 3px;
  height: 3px;
  margin: 0 11px;
  border-radius: 50%;
  background: #5f7892;
}

.hero-visual {
  position: relative;
  min-width: 0;
}

.visual-stage {
  position: relative;
  isolation: isolate;
  padding: 8px 0 0;
}

.visual-stage::before {
  content: '';
  position: absolute;
  inset: 12% 4% -6% 8%;
  z-index: -2;
  border-radius: 50%;
  background: radial-gradient(ellipse at center, rgba(54, 200, 187, 0.24), rgba(87, 117, 255, 0.12) 45%, transparent 72%);
  filter: blur(52px);
  pointer-events: none;
}

.hero-orbits {
  position: absolute;
  top: 50%;
  left: 50%;
  z-index: -1;
  width: 138%;
  max-width: none;
  height: auto;
  transform: translate(-48%, -50%) rotate(-6deg);
  pointer-events: none;
}

.shot-main {
  position: relative;
  z-index: 1;
  overflow: hidden;
  border: 1px solid rgba(156, 190, 233, 0.23);
  border-radius: 16px;
  background: #07101c;
  box-shadow:
    0 48px 90px -30px rgba(0, 0, 0, 0.88),
    0 16px 36px -18px rgba(0, 0, 0, 0.7),
    0 0 70px -22px rgba(72, 211, 197, 0.34),
    inset 0 1px 0 rgba(255, 255, 255, 0.08);
  transform: rotate(-1.15deg);
  transition: transform 0.6s cubic-bezier(0.2, 0.8, 0.2, 1), border-color 0.4s ease;
}

.shot-main img {
  display: block;
  width: 100%;
  height: auto;
  aspect-ratio: 1536 / 801;
  object-fit: cover;
}

.hero-visual:hover .shot-main {
  transform: rotate(-0.35deg) translateY(-3px);
  border-color: rgba(126, 240, 209, 0.32);
}

.shot-float {
  position: absolute;
  right: -12px;
  bottom: -42px;
  z-index: 3;
  width: 40%;
  overflow: hidden;
  border: 1px solid rgba(164, 197, 236, 0.28);
  border-radius: 12px;
  background: #07101c;
  box-shadow:
    0 30px 55px -18px rgba(0, 0, 0, 0.9),
    0 8px 20px -8px rgba(0, 0, 0, 0.65),
    inset 0 1px 0 rgba(255, 255, 255, 0.1);
  transform: rotate(2.6deg);
  transition: transform 0.6s cubic-bezier(0.2, 0.8, 0.2, 1);
}

.shot-float img {
  display: block;
  width: 100%;
  height: auto;
  aspect-ratio: 1441 / 972;
  object-fit: cover;
}

.hero-visual:hover .shot-float {
  transform: rotate(1.8deg) translateY(-4px);
}

.float-badge {
  position: absolute;
  left: -14px;
  bottom: -25px;
  z-index: 4;
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 11px 18px 11px 12px;
  border: 1px solid rgba(126, 240, 209, 0.26);
  border-radius: 16px;
  background: rgba(8, 20, 33, 0.82);
  box-shadow: 0 24px 46px -16px rgba(0, 0, 0, 0.8), inset 0 1px 0 rgba(255, 255, 255, 0.08);
  backdrop-filter: blur(16px);
  -webkit-backdrop-filter: blur(16px);
}

.badge-icon {
  display: grid;
  place-items: center;
  width: 38px;
  height: 38px;
  border-radius: 11px;
  color: #7cf0d4;
  background: rgba(126, 240, 209, 0.11);
  box-shadow: inset 0 0 0 1px rgba(126, 240, 209, 0.12);
}

.badge-copy {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.badge-copy strong {
  color: #effffb;
  font-size: 14px;
  font-weight: 700;
  line-height: 1.4;
  white-space: nowrap;
}

.badge-copy small {
  color: #9eb3ca;
  font-size: 13px;
  line-height: 1.4;
  white-space: nowrap;
}

.hero-caption {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 10px;
  margin: 62px 0 0;
  padding-left: 30px;
  color: #8fa6bf;
  font-size: 13.5px;
  line-height: 1.6;
  letter-spacing: 0.02em;
  text-align: center;
}

.caption-dot {
  width: 6px;
  height: 6px;
  flex: none;
  border-radius: 50%;
  background: #75ecd3;
  box-shadow: 0 0 10px rgba(117, 236, 211, 0.55);
}

.hero-strip {
  display: flex;
  align-items: center;
  gap: 36px;
  margin-top: 78px;
  padding: 25px 0;
  border-top: 1px solid rgba(152, 182, 220, 0.13);
  border-bottom: 1px solid rgba(152, 182, 220, 0.13);
}

.strip-label {
  flex: none;
  color: #8298b3;
  font-size: 13.5px;
  line-height: 1.6;
  letter-spacing: 0.02em;
}

.strip-list {
  display: flex;
  flex: 1;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-around;
  gap: 14px 28px;
}

.strip-item {
  display: inline-flex;
  align-items: center;
  gap: 10px;
  color: #b7c8dd;
  font-size: 14.5px;
  font-weight: 500;
  line-height: 1.5;
  white-space: nowrap;
}

.strip-item :deep(.ui-icon) {
  color: #81d9c8;
  opacity: 0.9;
}

@media (max-width: 1100px) {
  .hero-grid {
    gap: 38px;
  }

  .float-badge {
    left: -8px;
  }

  .strip-label {
    max-width: 150px;
  }
}

@media (max-width: 960px) {
  .hero {
    padding-top: 62px;
  }

  .hero-grid {
    grid-template-columns: 1fr;
    gap: 54px;
    min-height: 0;
  }

  .hero-copy {
    max-width: 640px;
  }

  .hero-visual {
    width: 100%;
    max-width: 680px;
    margin: 0 auto;
  }

  .hero-title {
    font-size: clamp(44px, 8vw, 68px);
  }

  .locale-en .hero-title {
    font-size: clamp(38px, 7vw, 64px);
  }

  .locale-ru .hero-title {
    font-size: clamp(36px, 6.1vw, 57px);
  }

  .hero-strip {
    flex-direction: column;
    align-items: stretch;
    gap: 22px;
    margin-top: 84px;
    padding: 24px 0;
  }

  .strip-label {
    max-width: none;
    text-align: center;
  }

  .strip-list {
    justify-content: center;
    gap: 16px 36px;
  }
}

@media (max-width: 560px) {
  .hero {
    padding-top: 46px;
  }

  .hero-grid {
    gap: 46px;
  }

  .hero-eyebrow {
    margin-bottom: 22px;
    font-size: 13px;
  }

  .hero-title {
    font-size: clamp(40px, 11.5vw, 56px);
    letter-spacing: -0.03em;
  }

  .locale-en .hero-title {
    font-size: clamp(35px, 9.8vw, 48px);
  }

  .locale-ru .hero-title {
    font-size: clamp(32px, 8.7vw, 40px);
  }

  .hero-tagline {
    margin-top: 22px;
    font-size: 15.5px;
    line-height: 1.85;
  }

  .hero-actions {
    flex-direction: column;
    align-items: stretch;
    margin-top: 28px;
  }

  .hero-actions :deep(.sb-button) {
    width: 100%;
  }

  .hero-meta {
    margin-top: 18px;
    font-size: 13px;
  }

  .shot-main {
    border-radius: 12px;
    transform: rotate(-1deg);
  }

  .shot-float {
    right: -4px;
    bottom: -30px;
    width: 42%;
    border-radius: 9px;
  }

  .float-badge {
    left: -4px;
    bottom: -22px;
    gap: 9px;
    padding: 8px 12px 8px 8px;
    border-radius: 13px;
  }

  .badge-icon {
    width: 32px;
    height: 32px;
    border-radius: 9px;
  }

  .badge-copy strong {
    font-size: 13px;
  }

  .badge-copy small {
    font-size: 12.5px;
  }

  .hero-caption {
    justify-content: flex-start;
    margin-top: 48px;
    padding-left: 4px;
    font-size: 13px;
    text-align: left;
  }

  .hero-strip {
    margin-top: 58px;
    padding: 24px 0 26px;
  }

  .strip-list {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 16px 14px;
    justify-items: start;
  }

  .strip-item {
    gap: 8px;
    font-size: 13px;
    white-space: normal;
  }
}

@media (max-width: 370px) {
  .badge-copy small {
    display: none;
  }
}
</style>
