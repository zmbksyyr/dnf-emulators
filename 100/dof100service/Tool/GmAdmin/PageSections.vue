<script setup>
import { Badge, Tabs, TabsList, TabsTrigger, TabsContent } from '@vben-core/shadcn-ui';

// 数据表和表单只移交一次。切换内容后保留勾选、校验状态和原有委托事件。
defineProps({
  label:String,
  panes:{type:Array,required:true},
  counts:Object,
  group:String,
});
const vPlace = {mounted(el,{value}) { el.append(...value); }};
</script>

<template>
  <Tabs :default-value="panes[0].name" class="min-w-0" :unmount-on-hide="false">
    <div class="vb-ui">
      <TabsList :aria-label="label" class="max-w-full h-auto flex-wrap justify-start">
        <TabsTrigger v-for="pane in panes" :key="pane.name" :value="pane.name"
          class="min-h-8 gap-2 px-3 data-[state=active]:text-primary">
          <component v-if="pane.icon" :is="pane.icon" class="hidden sm:inline-block size-4"/>
          {{pane.name}}
          <Badge v-if="counts" variant="secondary">{{counts[pane.id] || 0}}</Badge>
        </TabsTrigger>
      </TabsList>
    </div>
    <TabsContent v-for="(pane, i) in panes" :key="pane.name" :value="pane.name"
      class="min-w-0 data-[state=inactive]:hidden" force-mount>
      <div v-place="pane.nodes" :class="group && 'vs-pane'" :data-vs="group && group+'-'+i"></div>
    </TabsContent>
  </Tabs>
</template>
