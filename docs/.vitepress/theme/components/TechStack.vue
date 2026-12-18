<script setup lang="ts">
import { computed } from 'vue'
import UiIcon from './UiIcon.vue'
import { getHomeCopy, type HomeLocale } from './homeCopy'

const props = withDefaults(defineProps<{ locale?: HomeLocale }>(), { locale: 'zh' })
const copy = computed(() => getHomeCopy(props.locale))
</script>

<template>
  <section id="tech" class="sb-section tech-section">
    <div class="sb-container">
      <header class="sb-section-head">
        <div class="sb-heading">
          <p class="sb-eyebrow"><span class="sb-eyebrow-dash"></span>{{ copy.tech.eyebrow }}</p>
          <h2 class="sb-title">{{ copy.tech.title }}</h2>
        </div>
        <p class="sb-lead">{{ copy.tech.lead }}</p>
      </header>

      <div class="tech-shell">
        <div class="tech-intro">
          <div class="tech-intro-head">
            <span class="tech-icon"><UiIcon name="cpu" :size="24" :stroke-width="1.7" /></span>
            <h3>{{ copy.tech.introTitle }}</h3>
          </div>
          <p class="tech-text">{{ copy.tech.introText }}</p>

          <ul class="stack-list">
            <li v-for="tech in copy.tech.stack" :key="tech.name">
              <strong>{{ tech.name }}</strong>
              <span>{{ tech.role }}</span>
            </li>
          </ul>
        </div>

        <div class="arch-board">
          <div class="arch-board-head">
            <span class="arch-caption"><span class="arch-status"></span>{{ copy.tech.boardLabel }}</span>
            <span class="arch-meta" aria-hidden="true">SRCBOX / CORE</span>
          </div>

          <div class="arch-layers">
            <div v-for="layer in copy.tech.architecture" :key="layer.name" class="arch-layer">
              <span class="arch-index">{{ layer.index }}</span>
              <div class="arch-info">
                <strong>{{ layer.name }}</strong>
                <div class="arch-items">
                  <span v-for="item in layer.items" :key="item">{{ item }}</span>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
.tech-section {
  position: relative;
}

.tech-shell {
  position: relative;
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1.07fr);
  overflow: hidden;
  border: 1px solid var(--sb-border);
  border-radius: 26px;
  background:
    radial-gradient(ellipse 42% 74% at 96% 4%, rgba(115, 121, 255, 0.14), transparent 68%),
    radial-gradient(ellipse 44% 74% at 0% 100%, rgba(72, 205, 190, 0.11), transparent 68%),
    linear-gradient(135deg, #0b1829 0%, #081423 54%, #081222 100%);
  box-shadow:
    0 42px 84px -52px rgba(0, 0, 0, 0.9),
    inset 0 1px 0 rgba(255, 255, 255, 0.04);
}

.tech-shell::before {
  content: '';
  position: absolute;
  inset: 0;
  background-image: radial-gradient(rgba(145, 185, 235, 0.1) 1px, transparent 1px);
  background-size: 26px 26px;
  mask-image: linear-gradient(115deg, transparent 12%, rgba(0, 0, 0, 0.55) 62%, rgba(0, 0, 0, 0.85));
  -webkit-mask-image: linear-gradient(115deg, transparent 12%, rgba(0, 0, 0, 0.55) 62%, rgba(0, 0, 0, 0.85));
  pointer-events: none;
}

.tech-intro {
  position: relative;
  z-index: 1;
  min-width: 0;
  padding: 42px 38px 40px 46px;
}

.tech-intro-head {
  display: flex;
  align-items: center;
  gap: 14px;
}

.tech-icon {
  display: grid;
  place-items: center;
  flex: none;
  width: 46px;
  height: 46px;
  border: 1px solid rgba(126, 240, 209, 0.18);
  border-radius: 13px;
  color: #84ecd8;
  background: rgba(126, 240, 209, 0.085);
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.06);
}

.tech-intro h3 {
  margin: 0;
  color: #eff5ff;
  font-size: clamp(23px, 2.15vw, 30px);
  font-weight: 750;
  line-height: 1.35;
  letter-spacing: -0.015em;
  text-wrap: balance;
}

.tech-text {
  margin: 24px 0 0;
  color: #aabed5;
  font-size: 15px;
  line-height: 1.95;
}

.stack-list {
  display: flex;
  flex-wrap: wrap;
  gap: 9px;
  margin: 28px 0 0;
  padding: 0;
  list-style: none;
}

.stack-list li {
  position: relative;
  display: inline-flex;
  align-items: center;
  gap: 7px;
  min-height: 35px;
  padding: 5px 12px 5px 25px;
  border: 1px solid rgba(147, 180, 224, 0.13);
  border-radius: 10px;
  background: rgba(142, 174, 216, 0.055);
  line-height: 1.45;
}

.stack-list li::before {
  content: '';
  position: absolute;
  left: 12px;
  width: 5px;
  height: 5px;
  border-radius: 50%;
  background: #7eecd6;
  box-shadow: 0 0 8px rgba(126, 236, 214, 0.55);
}

.stack-list li:nth-child(4n + 2)::before {
  background: #7dcbff;
  box-shadow: 0 0 8px rgba(125, 203, 255, 0.5);
}

.stack-list li:nth-child(4n + 3)::before {
  background: #b5a8ff;
  box-shadow: 0 0 8px rgba(181, 168, 255, 0.5);
}

.stack-list li:nth-child(4n + 4)::before {
  background: #ffd18c;
  box-shadow: 0 0 8px rgba(255, 209, 140, 0.45);
}

.stack-list strong {
  color: #d3e2f5;
  font-size: 13.5px;
  font-weight: 650;
  letter-spacing: 0.005em;
  white-space: nowrap;
}

.stack-list span {
  color: #869db8;
  font-size: 13px;
  white-space: nowrap;
}

.stack-list span::before {
  content: '·';
  margin-right: 7px;
  color: #5f7894;
}

.arch-board {
  position: relative;
  z-index: 1;
  display: flex;
  flex-direction: column;
  align-self: stretch;
  min-width: 0;
  margin: 22px 22px 22px 0;
  padding: 24px 24px 22px;
  border: 1px solid rgba(143, 180, 228, 0.16);
  border-radius: 18px;
  background: rgba(5, 13, 24, 0.62);
  box-shadow:
    0 22px 46px -26px rgba(0, 0, 0, 0.75),
    inset 0 1px 0 rgba(255, 255, 255, 0.045);
}

.arch-board-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  padding: 0 2px 18px;
  border-bottom: 1px solid rgba(145, 178, 220, 0.1);
}

.arch-caption {
  display: inline-flex;
  align-items: center;
  gap: 9px;
  color: #c9d9ec;
  font-size: 13.5px;
  font-weight: 600;
  line-height: 1.5;
  letter-spacing: 0.02em;
}

.arch-status {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: #7fecd5;
  box-shadow: 0 0 10px rgba(127, 236, 213, 0.6);
}

.arch-meta {
  color: #6f8ca9;
  font-family: var(--vp-font-family-mono);
  font-size: 12.5px;
  font-weight: 500;
  line-height: 1.5;
  letter-spacing: 0.08em;
  white-space: nowrap;
}

.arch-layers {
  display: flex;
  flex: 1;
  flex-direction: column;
  justify-content: center;
  gap: 9px;
  margin-top: 18px;
}

.arch-layer {
  display: grid;
  grid-template-columns: 36px minmax(0, 1fr);
  align-items: start;
  gap: 13px;
  padding: 13px 15px 14px 13px;
  border: 1px solid rgba(143, 177, 221, 0.1);
  border-radius: 13px;
  background: linear-gradient(135deg, rgba(19, 36, 58, 0.56), rgba(11, 24, 41, 0.4));
  transition: border-color 0.25s ease, background-color 0.25s ease;
}

.arch-layer:hover {
  border-color: rgba(126, 240, 209, 0.24);
  background: linear-gradient(135deg, rgba(20, 42, 62, 0.68), rgba(12, 27, 45, 0.5));
}

.arch-index {
  display: grid;
  place-items: center;
  width: 36px;
  height: 36px;
  border: 1px solid rgba(126, 240, 209, 0.12);
  border-radius: 10px;
  color: #85ecd8;
  background: rgba(126, 240, 209, 0.07);
  font-family: var(--vp-font-family-mono);
  font-size: 12.5px;
  font-weight: 700;
  line-height: 1;
  letter-spacing: 0.03em;
}

.arch-info {
  min-width: 0;
  padding-top: 1px;
}

.arch-info strong {
  display: block;
  color: #e5effc;
  font-size: 15px;
  font-weight: 650;
  line-height: 1.55;
  letter-spacing: 0.005em;
}

.arch-items {
  display: flex;
  flex-wrap: wrap;
  gap: 5px 6px;
  margin-top: 8px;
}

.arch-items span {
  display: inline-flex;
  align-items: center;
  min-height: 24px;
  padding: 2px 8px;
  border: 1px solid rgba(146, 178, 220, 0.1);
  border-radius: 6px;
  color: #9bb4ce;
  background: rgba(117, 154, 203, 0.055);
  font-family: var(--vp-font-family-mono);
  font-size: 12.5px;
  font-weight: 500;
  line-height: 1.5;
}

@media (max-width: 980px) {
  .tech-shell {
    grid-template-columns: 1fr;
  }

  .tech-intro {
    padding: 36px 32px 10px;
  }

  .arch-board {
    margin: 24px 22px 22px;
  }
}

@media (max-width: 560px) {
  .tech-shell {
    border-radius: 21px;
  }

  .tech-intro {
    padding: 26px 22px 8px;
  }

  .tech-icon {
    width: 42px;
    height: 42px;
  }

  .tech-intro h3 {
    font-size: 23px;
  }

  .tech-text {
    margin-top: 20px;
    font-size: 14.5px;
    line-height: 1.9;
  }

  .stack-list {
    margin-top: 24px;
    gap: 7px;
  }

  .stack-list li {
    min-height: 33px;
    padding-right: 10px;
  }

  .arch-board {
    margin: 22px 12px 12px;
    padding: 17px 14px 14px;
    border-radius: 15px;
  }

  .arch-board-head {
    padding: 0 2px 14px;
  }

  .arch-meta {
    font-size: 11.5px;
    letter-spacing: 0.05em;
  }

  .arch-layers {
    margin-top: 14px;
    gap: 8px;
  }

  .arch-layer {
    grid-template-columns: 32px minmax(0, 1fr);
    gap: 11px;
    padding: 12px 12px 13px 10px;
  }

  .arch-index {
    width: 32px;
    height: 32px;
  }
}
</style>
