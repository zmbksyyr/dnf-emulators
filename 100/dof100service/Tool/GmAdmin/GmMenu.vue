<script setup>
import { Popover, PopoverAnchor } from '@vben-core/shadcn-ui';
import { PopoverContent } from 'reka-ui';

// 在弹窗内打开时保留其焦点范围，使用 Reka 不带 Portal 的内容插槽。
const props = defineProps({menu:HTMLElement, anchor:Object, close:Function, columns:Number});
function mount(slot) {
  if (slot && props.menu.parentElement!==slot) {
    slot.append(props.menu);
    props.menu.scrollTop=0;
  }
}
function focus(event) {
  event.preventDefault();
  props.menu.querySelector('[role="menuitem"]:enabled,button:enabled')?.focus({preventScroll:true});
}
function move(event) {
  const step = {ArrowUp:-props.columns, ArrowDown:props.columns, ArrowLeft:-1, ArrowRight:1}[event.key];
  if (!step) return;
  event.preventDefault();
  const items = [...props.menu.querySelectorAll('button:enabled')];
  if (items.length) items[(items.indexOf(document.activeElement)+items.length+step)%items.length]?.focus();
}
</script>
<template>
  <Popover :open="true" @update:open="open=>!open && close()">
    <PopoverAnchor :reference="anchor" hidden />
    <PopoverContent align="start" side="bottom" :collision-padding="7" role="presentation"
      class="gm-menu-surface" @open-auto-focus="focus" @close-auto-focus.prevent
      @escape-key-down.prevent="close(true)" @keydown="move">
      <div :ref="mount"></div>
    </PopoverContent>
  </Popover>
</template>
<style>
.gm-menu-surface { z-index:10000; outline:none }
.gm-menu-surface > div > [role=menu] { max-height:min(calc(100dvh - 16px),var(--reka-popover-content-available-height,100dvh)); overflow:auto }
</style>
