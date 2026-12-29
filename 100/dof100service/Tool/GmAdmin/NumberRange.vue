<script setup>
import { computed } from 'vue';
import { SliderRoot, SliderTrack, SliderRange, SliderThumb } from 'reka-ui';
import { VbenButton } from '@vben-core/shadcn-ui';

const props = defineProps({
  min: Number, max: Number, step: Number, value: Number,
  label: String, disabled: Boolean, change: Function, quickCounts: String,
});
const format = new Intl.NumberFormat('zh-CN', { maximumFractionDigits: 12 });

// 上限和预设值不一定是合法步长，向下对齐到以 min 为起点的刻度。
function floorStep(value) {
  const steps = (value - props.min) / props.step;
  const count = Math.floor(steps + Number.EPSILON * Math.max(1, steps) * 4);
  return Number((props.min + count * props.step).toPrecision(15));
}
const last = computed(() => floorStep(props.max));
const presets = computed(() => [...new Set([
  props.min,
  ...[...(props.quickCounts?.split(",").map(Number) ?? []), 100, 1000, 10000].filter(n => n > props.min && n < props.max).map(floorStep),
  last.value,
])]);
const position = computed(() => Math.max(props.min, Math.min(last.value, props.value)));
function slide([value]) {
  if (!props.disabled && Number.isFinite(value)) props.change(Math.min(value, last.value));
}
</script>

<template>
  <SliderRoot class="gm-number-slider" :min="min" :max="max" :step="step"
              :model-value="[position]" :disabled="disabled || last === min" @update:model-value="slide">
    <SliderTrack class="gm-number-track"><SliderRange class="gm-number-fill" /></SliderTrack>
    <SliderThumb class="gm-number-thumb" :aria-label="label + '滑块'" :aria-valuetext="format.format(position)" />
  </SliderRoot>
  <div class="arad-range-scale" aria-hidden="true">
    <span>{{ format.format(min) }}</span><span>{{ format.format(max) }}</span>
  </div>
  <div class="arad-presets" role="group" :aria-label="label + '预设'">
    <VbenButton v-for="number in presets" :key="number" type="button" size="sm"
                :variant="number === value ? 'secondary' : 'outline'"
                :data-count="number" :aria-pressed="number === value" :disabled="disabled" @click="change(number)">
      {{ format.format(number) }}
    </VbenButton>
  </div>
</template>

<style>
.arad-range .gm-number-slider {
  position:relative; display:flex; align-items:center; width:100%; height:24px;
  touch-action:none; user-select:none; cursor:pointer;
}
.arad-range .gm-number-slider[data-disabled] { cursor:default; opacity:.5 }
.arad-range .gm-number-track {
  position:relative; width:100%; height:6px; overflow:hidden; border-radius:8px; background:var(--vb-line);
}
.arad-range .gm-number-fill { position:absolute; height:100%; background:var(--vb-primary) }
.arad-range .gm-number-thumb {
  display:block; width:17px; height:17px; background:var(--vb-panel);
  border:2px solid var(--vb-primary); border-radius:50%; box-shadow:0 1px 4px #0002;
}
.arad-range .gm-number-thumb:focus-visible { outline:3px solid var(--gm-focus); outline-offset:2px }
body.vben-gm .arad-range-scale { margin:1px 0 8px; color:var(--vb-muted) }
body.vben-gm .arad-presets button { min-height:30px; color:var(--vb-text); font-variant-numeric:tabular-nums }
</style>
