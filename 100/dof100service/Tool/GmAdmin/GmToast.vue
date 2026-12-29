<script setup>
import { ref } from 'vue';
import {
  ToastAction, ToastClose, ToastDescription, ToastProvider, ToastRoot, ToastTitle, ToastViewport,
} from 'reka-ui';

const props = defineProps({
  text: String,
  tone: String,
  title: String,
  actions: Array,
});
// 每条通知由 widget 的 key 独立挂载，旧的关闭计时器随组件卸载。
const open = ref(true);
const duration = props.title === '等待投递' ? 6000 : props.tone === 'success' ? 3500 : Infinity;
const inline = props.title === '已加入清单';
</script>

<template>
  <ToastProvider label="操作提示" disable-swipe disable-hover-pause disable-window-blur-pause>
    <ToastViewport class="gm-toast-viewport" label="操作提示" :hotkey="[]" />
    <ToastRoot v-model:open="open" class="gm-feedback" :class="{ 'gm-inline-added': inline }"
               :data-tone="tone" :duration="duration" :tabindex="inline ? -1 : 0"
               :type="tone === 'error' ? 'foreground' : 'background'"
               @escape-key-down.prevent="open = false">
      <div class="gm-feedback-copy">
        <ToastTitle as="strong">{{ title }}</ToastTitle>
        <ToastDescription as="p">{{ text }}</ToastDescription>
      </div>
      <div class="gm-feedback-actions">
        <ToastAction v-for="(action, index) in actions" :key="index" class="secondary" :hidden="!action.run"
                     :alt-text="action.label" :close-on-click="false" @click="action.run">
          {{ action.label }}
        </ToastAction>
        <ToastClose class="secondary" aria-label="关闭操作提示">关闭</ToastClose>
      </div>
    </ToastRoot>
  </ToastProvider>
</template>

<style>
.gm-toast-host, .gm-toast-viewport {
  position:fixed; inset:auto 0 0 auto; width:0; height:0; padding:0; margin:0;
  border:0; list-style:none; z-index:12000;
}
.gm-toast-host .gm-feedback { list-style:none; max-height:calc(100dvh - 40px); overflow:auto }
.gm-toast-host .gm-feedback-actions { flex-wrap:wrap }
[data-gm-modal] > .gm-toast-host .gm-feedback:not(.gm-inline-added) {
  bottom:82px; max-height:calc(100dvh - 110px);
}
</style>
