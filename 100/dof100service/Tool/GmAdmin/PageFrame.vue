<script setup>
import { computed, onMounted, ref, shallowRef } from 'vue';
import { useEventListener } from '@vueuse/core';
import { Badge, Card, CardContent } from '@vben-core/shadcn-ui';
import Page from '@gm/page';
import { Globe, UserRound } from '@lucide/vue';

const props = defineProps(['current','title']);
const host = ref(null);
const role = shallowRef(null);
const scope = {
  'event-center':'全服活动','drop-rates':'全服配置','dungeon-rules':'副本档案',
  'guild-hall':'公会管理',gifts:'全服活动',clears:'全服查询',assist:'全服配置',
  'self-loop':'全服配置','hot-update':'服务端','auction-bot':'全服配置','channel-manager':'全服配置',
  'pickup-announce':'全服配置','account-manager':'账号管理','item-query':'全服查询',
};
const label = computed(()=>scope[props.current]);
function update() {
  const row = window.DNF100GMContext.getCharacter();
  role.value = row ? { name:row.name, ids:GmTarget.display(row), online:row.online } : null;
}
useEventListener(document,['dnf100:character-selected','dnf100:characters-updated','dnf100:state-changed'],update);
onMounted(()=>{
  // 整体挂入 Page，保持 #content 的子元素、表单与列表滚动位置。
  host.value.append(document.getElementById('content'));
  update();
});
</script>

<template>
  <div class="vp-scope">
    <div v-if="current!=='overview'" class="flex min-w-0 items-center gap-2">
      <Badge v-if="label" variant="secondary" class="gap-1.5 px-2 py-1"><Globe :size="14"/>{{label}}</Badge>
      <template v-else-if="role">
        <Badge variant="secondary" class="min-w-0 gap-1.5 px-2 py-1" :title="role.ids">
          <UserRound :size="14" :class="role.online?'text-emerald-500':'text-muted-foreground'"/>
          <span class="truncate">{{role.name}}</span>
        </Badge>
        <span class="hidden text-xs text-muted-foreground xl:inline">{{role.ids}}</span>
      </template>
    </div>
  </div>
  <Teleport to="#detail">
    <Page class="vp-page" :aria-label="title"
      content-class="vp-main min-w-0 p-2 md:p-4">
      <Card class="vp-card min-w-0 gap-0 py-0">
        <CardContent class="vp-body min-w-0 p-2.5 md:p-4">
          <div ref="host" class="vp-mount"></div>
        </CardContent>
      </Card>
    </Page>
  </Teleport>
</template>
