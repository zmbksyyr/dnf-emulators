<script setup>
import { ClipboardList, SlidersHorizontal, X } from '@lucide/vue';

// 工具栏图标随工作区挂载一次。行操作使用按钮原有文字，无需逐行监听和追加图标。
</script>

<template>
  <Teleport to="#batch-open"><ClipboardList :size="16" aria-hidden="true"/></Teleport>
  <Teleport to="#batch-title"><ClipboardList :size="19" aria-hidden="true"/></Teleport>
  <Teleport to="#batch-close"><X :size="18" aria-hidden="true"/></Teleport>
  <Teleport to="#mail-close"><X :size="18" aria-hidden="true"/></Teleport>
  <Teleport to="#send-filter"><SlidersHorizontal :size="15" aria-hidden="true"/></Teleport>
</template>
