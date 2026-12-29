<script setup>
import { Dialog, DialogContent, DialogTitle, Sheet, SheetContent, SheetTitle } from '@vben-core/shadcn-ui';
import { ConfigProvider } from 'reka-ui';
import { onBeforeUnmount } from 'vue';

// 业务表单由控制器持有。仅移动节点，保留输入、选区、监听器和已经挂载的子组件。
const props = defineProps({
  panel: { type: HTMLElement, required: true },
  title: String,
  layer: Number,
  sheet: Boolean,
  modeless: Boolean,
  cancel: Function,
  detached: Function,
});
// 独立 render 根的 Vue useId 从同一初值开始。按层区分，防止内层 aria-labelledby 指向外层标题。
let observer, nextId = 0;
const modalId = () => `gm-modal-${props.layer}-${++nextId}`;
// 控制器在 openModal 返回后可能立即 focus() / select()。先记住目标，等焦点圈就绪再交给 Reka。
let requestedFocus = props.panel.contains(document.activeElement) ? document.activeElement : null;
function remember(event) {
  requestedFocus = event.target;
}
props.panel.addEventListener('focusin', remember);
function place(slot) {
  if (!slot || props.panel.parentElement === slot) return;
  props.panel.removeEventListener('focusin', remember);
  if (slot.moveBefore && slot.isConnected && props.panel.isConnected) {
    slot.moveBefore(props.panel, null);
  } else {
    slot.append(props.panel);
  }
  observer = new MutationObserver(() => {
    if (!slot.contains(props.panel)) props.detached();
  });
  observer.observe(slot, { childList: true });
}
onBeforeUnmount(() => {
  props.panel.removeEventListener('focusin', remember);
  observer?.disconnect();
});
function focus(event) {
  const panel = props.panel;
  if (panel.contains(document.activeElement)) return event.preventDefault();
  const target = panel.contains(requestedFocus) ? requestedFocus : panel.querySelector('[autofocus]:enabled');
  if (target) {
    event.preventDefault();
    target.focus({ preventScroll: true });
  }
}
function escape(event) {
  if (event.defaultPrevented || event.isComposing || props.panel.querySelector('.gm-menu-surface')) {
    event.preventDefault();
  }
}
</script>

<template>
  <ConfigProvider :use-id="modalId">
    <component :is="sheet ? Sheet : Dialog" :open="true" :modal="!modeless" @update:open="value => !value && cancel()">
      <component
        :is="sheet ? SheetContent : DialogContent"
        v-bind="sheet ? { side: 'right' } : { showCloseButton: false }"
        :open="true" :modal="!modeless" force-mount :z-index="layer"
        :class="['gm-modal-frame', { 'gm-modal-sheet': sheet }]"
        @interact-outside.prevent
        @escape-key-down="escape"
        @open-auto-focus="focus"
        @close-auto-focus.prevent
        @close="panel.hasAttribute('data-close-outside') && cancel()"
      >
        <component :is="sheet ? SheetTitle : DialogTitle" class="gm-modal-title">{{ title }}</component>
        <div :ref="place" class="gm-modal-slot"></div>
      </component>
    </component>
  </ConfigProvider>
</template>

<style>
.gm-modal-title {
  position: absolute !important;
  width: 1px !important;
  height: 1px !important;
  overflow: hidden !important;
  clip-path: inset(50%);
}
.gm-modal-slot { display: contents }
body .gm-modal-frame[role=dialog] {
  position: fixed;
  inset: 0;
  width: 100vw;
  max-width: none;
  height: 100dvh;
  display: grid;
  place-items: center;
  padding: 0;
  border: 0;
  background: transparent;
  box-shadow: none;
  outline: 0;
  pointer-events: none !important;
  animation: none;
  transform: none;
}
body .gm-modal-frame.gm-modal-sheet { justify-items: end }
body .gm-modal-slot > [open] { pointer-events: auto }
body .bg-overlay:has(+ .gm-modal-frame) { background: #070b175c; pointer-events: auto }
</style>
