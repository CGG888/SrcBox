<script setup lang="ts">
import { computed } from 'vue'
import UiIcon from './UiIcon.vue'
import { getHomeCopy, guideHref, type HomeLocale } from './homeCopy'

const props = withDefaults(defineProps<{ locale?: HomeLocale }>(), { locale: 'zh' })
const copy = computed(() => getHomeCopy(props.locale))
</script>

<template>
  <section id="features" class="sb-section features-section">
    <div class="sb-container">
      <header class="sb-section-head">
        <div class="sb-heading">
          <p class="sb-eyebrow"><span class="sb-eyebrow-dash"></span>{{ copy.features.eyebrow }}</p>
          <h2 class="sb-title">{{ copy.features.title }}</h2>
        </div>
        <p class="sb-lead">{{ copy.features.lead }}</p>
      </header>

      <div class="features-grid">
        <article
          v-for="(item, index) in copy.features.items"
          :key="item.title"
          class="feature-card"
          :class="`accent-${item.accent}`"
          :style="{ '--reveal-delay': `${index * 55}ms` }"
        >
          <div class="feature-icon">
            <UiIcon :name="item.icon" :size="25" :stroke-width="1.7" />
          </div>
          <h3>{{ item.title }}</h3>
          <p>{{ item.description }}</p>
          <div class="feature-tags">
            <span v-for="tag in item.tags" :key="tag">{{ tag }}</span>
          </div>
        </article>
      </div>

      <div class="features-foot">
        <a class="sb-text-link" :href="guideHref(locale, 'features')">
          <span>{{ copy.features.linkLabel }}</span>
          <UiIcon name="arrow-right" :size="16" />
        </a>
      </div>
    </div>
  </section>
</template>

<style scoped>
.features-section {
  position: relative;
}

.features-grid {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 20px;
}

.feature-card {
  --accent: #7eefd5;
  --accent-rgb: 126, 239, 213;
  position: relative;
  isolation: isolate;
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  min-width: 0;
  padding: 30px 28px 28px;
  overflow: hidden;
  border: 1px solid var(--sb-border);
  border-radius: 22px;
  background:
    radial-gradient(ellipse 85% 65% at 0% 0%, rgba(var(--accent-rgb), 0.075), transparent 66%),
    linear-gradient(155deg, rgba(13, 28, 46, 0.82), rgba(8, 17, 30, 0.92));
  box-shadow:
    0 26px 50px -36px rgba(0, 0, 0, 0.85),
    inset 0 1px 0 rgba(255, 255, 255, 0.035);
  transition: transform 0.35s cubic-bezier(0.2, 0.8, 0.2, 1), border-color 0.35s ease, background-color 0.35s ease;
}

.feature-card::after {
  content: '';
  position: absolute;
  top: 0;
  left: 28px;
  width: 52px;
  height: 1px;
  background: linear-gradient(90deg, rgba(var(--accent-rgb), 0.85), transparent);
  opacity: 0.55;
  transition: width 0.4s ease, opacity 0.4s ease;
}

.feature-card:hover {
  transform: translateY(-4px);
  border-color: rgba(var(--accent-rgb), 0.32);
  box-shadow:
    0 34px 58px -36px rgba(0, 0, 0, 0.92),
    0 0 44px -22px rgba(var(--accent-rgb), 0.45),
    inset 0 1px 0 rgba(255, 255, 255, 0.055);
}

.feature-card:hover::after {
  width: 110px;
  opacity: 1;
}

.accent-sky {
  --accent: #7ccbff;
  --accent-rgb: 124, 203, 255;
}

.accent-rose {
  --accent: #ff9ab6;
  --accent-rgb: 255, 154, 182;
}

.accent-violet {
  --accent: #b4a7ff;
  --accent-rgb: 180, 167, 255;
}

.accent-aqua {
  --accent: #72e5f1;
  --accent-rgb: 114, 229, 241;
}

.accent-amber {
  --accent: #ffd28e;
  --accent-rgb: 255, 210, 142;
}

.feature-icon {
  display: grid;
  place-items: center;
  width: 50px;
  height: 50px;
  border: 1px solid rgba(var(--accent-rgb), 0.18);
  border-radius: 14px;
  color: var(--accent);
  background: rgba(var(--accent-rgb), 0.09);
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.07);
}

.feature-card h3 {
  margin: 24px 0 0;
  color: #eef4ff;
  font-size: 20px;
  font-weight: 700;
  line-height: 1.45;
  letter-spacing: -0.01em;
  text-wrap: balance;
}

.feature-card p {
  margin: 11px 0 0;
  color: #9eb1c8;
  font-size: 14.5px;
  line-height: 1.9;
}

.feature-tags {
  display: flex;
  flex-wrap: wrap;
  gap: 7px;
  margin-top: auto;
  padding-top: 24px;
}

.feature-tags span {
  display: inline-flex;
  align-items: center;
  min-height: 27px;
  padding: 3px 10px;
  border: 1px solid rgba(155, 183, 220, 0.11);
  border-radius: 999px;
  color: #9db3cd;
  background: rgba(147, 172, 205, 0.055);
  font-size: 13px;
  font-weight: 500;
  line-height: 1.45;
  letter-spacing: 0.015em;
}

.features-foot {
  display: flex;
  justify-content: flex-end;
  margin-top: 26px;
}

@media (max-width: 1050px) {
  .features-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (max-width: 680px) {
  .features-grid {
    grid-template-columns: 1fr;
    gap: 14px;
  }

  .feature-card {
    padding: 24px 22px 24px;
    border-radius: 19px;
  }

  .feature-card h3 {
    margin-top: 20px;
    font-size: 19px;
  }

  .feature-card p {
    font-size: 14.5px;
    line-height: 1.85;
  }

  .feature-tags {
    padding-top: 20px;
  }

  .features-foot {
    justify-content: flex-start;
    margin-top: 22px;
  }
}
</style>
