<script setup>
import { ToggleGroup, ToggleGroupItem } from '@vben-core/shadcn-ui';

// 业务层可以从表单校验、深链或待办提醒切换选项。选中值始终由同一入口控制。
const props = defineProps({
  label:String, items:Array, value:String, change:Function,
  attr:{type:String,default:'data-section'}, buttonClass:String
});
function select(key) {
  if (key != null && key !== '' && key !== props.value) props.change(key);
}
</script>

<template>
  <ToggleGroup v-if="items.length" type="single" class="vb-ui gm-switch-group max-w-full flex-wrap bg-muted p-1"
    :spacing="1" :aria-label="label" :model-value="value" @update:model-value="select">
    <ToggleGroupItem v-for="[key,text] in items" :key="key" :value="key" :[attr]="key"
      :class="buttonClass" class="h-8 data-[state=on]:bg-background data-[state=on]:text-primary">
      {{ text }}
    </ToggleGroupItem>
  </ToggleGroup>
</template>
