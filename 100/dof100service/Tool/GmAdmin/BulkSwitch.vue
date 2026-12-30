<script setup>
import { Badge, Checkbox, VbenButton } from '@vben-core/shadcn-ui';

defineProps({
  label:String, onLabel:String, offLabel:String, action:Function, disabled:Boolean,
  count:Number, total:Number, pageSize:Number, pageCount:Number
});
</script>

<template>
  <div class="gm-selection-bar" role="group" :aria-label="label+'批量操作'">
    <label>
      <Checkbox data-bulk="page" :disabled="disabled || !pageSize" aria-label="本页全选"
        :model-value="pageCount > 0 && pageCount < pageSize ? 'indeterminate' : pageCount > 0" :indeterminate="pageCount > 0 && pageCount < pageSize"
        @update:model-value="action('page')" />
      本页全选
    </label>
    <VbenButton type="button" data-bulk="all" variant="ghost" size="sm" :disabled="disabled || count === total" @click="action('all')">全选筛选结果</VbenButton>
    <VbenButton type="button" data-bulk="invert" variant="ghost" size="sm" :disabled="disabled || !total" title="反选全部筛选结果" @click="action('invert')">反选</VbenButton>
    <VbenButton type="button" data-bulk="clear" variant="ghost" size="sm" :disabled="disabled || !count" @click="action('clear')">清空</VbenButton>
    <Badge variant="secondary" aria-live="polite">已选 {{ count }} / {{ total }}</Badge>
    <div class="gm-selection-actions">
      <VbenButton type="button" data-bulk="on" size="sm" :disabled="disabled || !count" @click="action('on')">{{ onLabel }}</VbenButton>
      <VbenButton type="button" data-bulk="off" variant="outline" size="sm" :disabled="disabled || !count" @click="action('off')">{{ offLabel }}</VbenButton>
    </div>
  </div>
</template>
