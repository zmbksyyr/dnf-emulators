<script setup>
import { ref } from 'vue';
import { ConfigProvider } from 'reka-ui';
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent,
  AlertDialogDescription, AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, VbenButton,
} from '@vben-core/shadcn-ui';

const props = defineProps({
  portal:Object, title:String, message:String, initial:String, submit:String, finish:Function,
});
const value = ref(props.initial);
const input = ref(null);
const accept = () => props.finish(true, value.value);
const cancel = () => props.finish(false);
function focusInput() {
  if (props.initial !== undefined) requestAnimationFrame(() => {
    input.value?.focus({preventScroll:true});
    input.value?.select();
  });
}
</script>

<template>
  <ConfigProvider :teleport-to="portal">
    <AlertDialog :open="true" @update:open="open => !open && cancel()">
      <AlertDialogContent open centered class="gm-confirm" :z-index="100500" @close="cancel"
        @open-auto-focus="focusInput" @close-auto-focus.prevent>
        <AlertDialogHeader class="gm-confirm-header">
          <AlertDialogTitle>{{ title }}</AlertDialogTitle>
        </AlertDialogHeader>
        <AlertDialogDescription class="gm-confirm-message">{{ message }}</AlertDialogDescription>
        <input v-if="initial !== undefined" ref="input" v-model="value" type="text"
          class="gm-confirm-input" :aria-label="message" @keydown.enter.stop.prevent="!$event.isComposing && accept()" />
        <AlertDialogFooter class="gm-confirm-actions">
          <AlertDialogCancel as-child>
            <VbenButton type="button" variant="outline" data-gm-confirm="cancel" @click.capture="cancel">取消</VbenButton>
          </AlertDialogCancel>
          <AlertDialogAction as-child>
            <VbenButton type="button" data-gm-confirm="accept" @click.capture="accept">{{ submit }}</VbenButton>
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  </ConfigProvider>
</template>

<style>
.gm-confirm-host .gm-confirm[data-slot=alert-dialog-content] {
  display:flex;flex-direction:column;gap:0;padding:0;overflow:hidden;
  width:min(460px,100vw - 24px);max-height:calc(100dvh - 32px);
  background:var(--vb-panel,hsl(var(--vben-background)));color:var(--vb-text,hsl(var(--foreground)));
  border:1px solid var(--vb-line,hsl(var(--vben-border)));border-radius:12px;
}
.gm-confirm .gm-confirm-header {
  flex:none;padding:14px 20px;text-align:left;
  background:var(--gm-table-head,color-mix(in srgb,hsl(var(--vben-primary)) 12%,transparent));
}
.gm-confirm .gm-confirm-header [data-slot=alert-dialog-title] {margin:0;font-size:16px;font-weight:600;line-height:1.5}
.gm-confirm .gm-confirm-message {
  margin:0;padding:20px;overflow:auto;min-height:0;color:inherit;
  white-space:pre-wrap;overflow-wrap:anywhere;font-size:14px;line-height:1.7;
}
.gm-confirm .gm-confirm-input {
  margin:0 20px 14px;width:auto;padding:7px 10px;border:1px solid var(--vb-line,hsl(var(--vben-border)));
  border-radius:6px;color:inherit;background:transparent;
}
.gm-confirm .gm-confirm-actions {display:flex;flex-direction:row;justify-content:flex-end;gap:8px;padding:0 20px 16px}
.gm-confirm .gm-confirm-actions button {min-width:76px;margin:0}
</style>
