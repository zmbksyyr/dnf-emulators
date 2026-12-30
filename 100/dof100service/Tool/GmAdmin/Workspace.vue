<script setup>
import { computed, onMounted, ref, shallowRef, nextTick } from 'vue';
import { useEventListener } from '@vueuse/core';
import { Card, CardHeader, CardTitle, CardContent, Badge, Progress, VbenAvatar, VbenButton, buttonVariants } from '@vben-core/shadcn-ui';
import WorkbenchHeader from '@gm/dashboard/workbench/workbench-header.vue';
import WorkbenchQuickNav from '@gm/dashboard/workbench/workbench-quick-nav.vue';
import { Backpack, Send, Coins, Gem, Zap, ChartNoAxesCombined, ChevronRight,
  ScrollText, Mail, Map, SlidersHorizontal, Swords, UserRoundCheck, WandSparkles,
  Heart, Database, PencilLine, ArrowRightLeft, CircleCheck, Settings2 } from '@lucide/vue';

const emit = defineEmits(['go']);
const api = window.DNF100GMContext;
const job = characterJob;
const target = GmTarget;
const { routes, read, save } = window.GmNavigation;
const role = shallowRef(null);
const members = shallowRef([]);
const memberHost = ref(null);
const memberStart = ref(0);
const memberSize = 12;
const visibleMembers = computed(()=>members.value.slice(memberStart.value,memberStart.value+memberSize));
let pager;
function memberPage(offset) {
  memberStart.value = offset;
  pager?.update(members.value.length,offset);
}
const pending = ref(false);
const progress = shallowRef(null);
const panel = ref(null);
const selector = ref(null);
const root = ref(null);
const metrics = [
  {key:'gold',icon:Coins}, {key:'cera',icon:Gem}, {key:'exp',icon:ChartNoAxesCombined}, {key:'fatigue',icon:Zap}
];
const available = computed(()=>progress.value?.fatigue!=null && progress.value.fatigueLimit>0);
const percent = computed(()=>available.value ? Math.min(100,Math.max(0,100*progress.value.fatigue/progress.value.fatigueLimit)) : 0);
function update() {
  const active=api.getCharacter();
  pending.value=api.getStatus().busy;
  const targetChanged = role.value?.id !== active?.id;
  role.value=active ? {...active, job:characterJob(active), ids:GmTarget.display(active)} : null;
  members.value=active && active.accountId!=null ? api.getCharacters().filter(row=>row.accountId===active.accountId) : [];
  if (targetChanged || memberStart.value >= members.value.length) {
    const index = Math.max(0,members.value.findIndex(item=>item.id===active?.id));
    memberPage(Math.floor(index/memberSize)*memberSize);
  } else memberPage(memberStart.value);
  progress.value=window.GmOverviewActions?.progress;
}
function portrait(row) {
  return row && Number.isInteger(+row.classId) && row.classId>=0 && row.classId<=15
    ? Object.fromEntries(window.GmTargets.portraitPosition(row).split(' ').map((v,i)=>[i?'--sprite-y':'--sprite-x',v])) : {};
}
function choose() { document.querySelector('.arad-character-open').click(); }
async function switchTo(id) {
  if (pending.value || role.value?.id===id) return;
  try { await api.selectCharacter(id); }
  catch { api.toast('角色暂时无法读取，请重试。',true); }
}
function inventory() { window.GmOverview.showSection('items'); }
function send() { document.getElementById('send-mail').click(); }
function mountControls() {
  // 原控件保留能力校验、禁用态、回执和右键菜单，数值仅有一个数据源。
  const side=root.value.closest('.arad-overview-side');
  const old=side.querySelector('.arad-metrics');
  for (const el of [...old.children]) {
    const holder=root.value.querySelector('[data-field="'+el.dataset.tone+'"] .wb-value');
    if (holder) {
      el.classList.add('flex','flex-col','w-full','items-start','gap-2','text-left','hover:text-primary','cursor-pointer','disabled:cursor-default');
      if(el.dataset.tone==='sp') el.querySelector('span').textContent='可用 SP';
      el.querySelector('span').classList.add('text-sm','text-muted-foreground');
      el.querySelector('strong').classList.add('text-lg','md:text-2xl','font-semibold','tabular-nums','break-all');
      holder.prepend(el);
    }
  }
  old.hidden=true;
  const form=side.querySelector('.gm-progression');
  if (form) {
    panel.value.append(form);
    form.querySelector('.progression-actions').classList.add('grid','grid-cols-2','sm:grid-cols-3','xl:grid-cols-4','gap-2');
    form.querySelector('h3').hidden=true;
    for(const el of form.querySelectorAll('.progression-actions button')) {
      if (el.dataset.progressAction==='complete-quests') {
        el.setAttribute('aria-label','一键完成主线任务');
        const title=el.querySelector('span:last-child');
        if (title) title.textContent='一键主线';
      }
      el.classList.add(...buttonVariants({variant:el.classList.contains('danger')?'destructive':'outline'}).split(' '));
      if (['grow','complete-quests'].includes(el.dataset.progressAction) || el.id==='premium-open') el.classList.add('wb-primary');
    }
  }
}
const options=[
  ['quests',ScrollText,'#3478f6'], ['mail',Mail,'#13b981'], ['raid-progress',Swords,'#ed9353'],
  ['weiyang',Map,'#9364e8'], ['dungeon-rules',SlidersHorizontal,'#ee627c'], ['mercenary',UserRoundCheck,'#0db6c6'],
  ['equip-options',WandSparkles,'#e5a322'], ['save-values',Database,'#4274d6'], ['wedding',Heart,'#e4679a']
].filter(([key])=>routes.has(key)).map(([key,icon,color])=>({key,icon,color,title:routes.get(key).dataset.gmTitle}));
const prefs='gm100.overview-hidden-pages.v2';
const savedLinks=read(prefs,read('gm100.overview-hidden-pages.v1',null));
const hidden=ref(Array.isArray(savedLinks)?savedLinks:['equip-options','save-values','wedding']);
const links=computed(()=>options.filter(({key})=>!hidden.value.includes(key)));
function customize(key) {
  const list=hidden.value;
  hidden.value=list.includes(key)?list.filter(id=>id!==key):[...list,key];
  save(prefs,hidden.value);
  nextTick(accessibleLinks);
}
function accessibleLinks() {
  root.value.querySelectorAll('.wb-quick [data-slot=card-content]>div').forEach(el=>{
    el.setAttribute('role','button');
    el.tabIndex=0;
  });
}
function keyOpen(event) {
  if(event.target.matches('[role=button]')) { event.preventDefault();event.target.click(); }
}
useEventListener(document,'pointerdown',event=>{
  if(selector.value?.open && !selector.value.contains(event.target)) selector.value.open=false;
});
useEventListener(document,'keydown',event=>{if(event.key==='Escape' && selector.value) selector.value.open=false;});
useEventListener(document,['dnf100:character-selected','dnf100:characters-updated'],update);
useEventListener(document,'dnf100:state-changed',()=>{pending.value=api.getStatus().busy;});
useEventListener(document,'dnf100:overview-progress',()=>{progress.value=window.GmOverviewActions?.progress;});
onMounted(()=>{
  pager=GmUI.pager(memberHost.value,{label:'同账号角色',size:memberSize,onPage:memberPage});
  mountControls(); update(); accessibleLinks();
});
</script>
<template>
  <div class="wb flex flex-col gap-3 lg:gap-5 text-foreground text-sm" ref="root">
    <WorkbenchHeader class="wb-profile items-center" avatar="assets/class-portraits.png" :style="portrait(role)">
      <template #title>
        <span class="mr-3 break-all">{{ role?.name || '请选择角色' }}</span>
        <Badge v-if="role" variant="secondary" :class="role.online?'text-emerald-600 bg-emerald-500/10 dark:text-emerald-400':''">{{ role.online?'在线':'离线' }}</Badge>
      </template>
      <template #description>
        <span class="flex flex-wrap gap-x-4 text-muted-foreground" v-if="role">
          <span>Lv.{{ role.level }} · {{ role.job }}</span><span v-if="role.ids">{{ role.ids }}</span>
        </span>
      </template>
      <template #actions>
        <VbenButton class="wb-inventory-open gap-2" variant="outline" :disabled="!role" @click="inventory"><Backpack :size="16"/>背包管理</VbenButton>
        <VbenButton class="wb-send gap-2 ml-3" :disabled="!role||pending" @click="send"><Send :size="16"/>物品发送</VbenButton>
      </template>
    </WorkbenchHeader>
    <div class="grid grid-cols-2 lg:grid-cols-4 gap-3 lg:gap-5">
      <Card v-for="stat in metrics" :key="stat.key" :data-field="stat.key" class="wb-stat group relative flex-row items-center justify-between p-4 lg:p-6 gap-1">
        <div class="wb-value min-w-0 flex-1"></div>
        <component :is="stat.icon" class="size-6 lg:size-9 shrink-0 pointer-events-none" :class="{
          'text-amber-500':stat.key==='gold','text-sky-500':stat.key==='cera',
          'text-violet-500':stat.key==='exp','text-emerald-500':stat.key==='fatigue'}"/>
        <template v-if="stat.key==='fatigue'">
          <div class="wb-stamina -order-1 flex flex-col gap-2"><span class="text-sm text-muted-foreground">剩余疲劳</span>
            <strong class="text-lg font-semibold md:text-2xl">{{available?progress.fatigue:'—'}} <small class="text-sm text-muted-foreground font-normal" v-if="available">/ {{progress.fatigueLimit}}</small></strong>
          </div>
          <Progress v-if="available" class="absolute bottom-0 left-0 h-1" :model-value="percent"/>
        </template>
        <PencilLine class="wb-pencil absolute right-3 top-3 text-muted-foreground opacity-0 group-hover:opacity-100 pointer-events-none" v-else :size="13"/>
      </Card>
    </div>
    <div class="grid grid-cols-1 lg:grid-cols-5 gap-3 lg:gap-5">
      <Card class="wb-growth justify-between lg:col-span-3 gap-4 lg:gap-6">
        <CardHeader class="flex items-center justify-between gap-1">
          <CardTitle class="text-lg">角色成长</CardTitle>
        </CardHeader>
        <CardContent class="grid grid-cols-3 gap-3">
          <div v-for="field in ['level','sp','custom']" :key="field" class="relative group" :data-field="field"><div class="wb-value"></div><PencilLine class="wb-pencil absolute right-3 top-3 text-muted-foreground opacity-0 group-hover:opacity-100 pointer-events-none" :size="13"/></div>
        </CardContent>
        <CardContent><div class="wb-actions" ref="panel"></div></CardContent>
      </Card>
      <div class="wb-links self-start relative lg:col-span-2" @keydown.enter="keyOpen" @keydown.space="keyOpen">
        <WorkbenchQuickNav class="wb-quick" title="快捷导航" :items="links" @click="item=>emit('go',item.key)"/>
        <details class="wb-preferences absolute top-5 right-5 z-10" ref="selector">
          <summary class="list-none cursor-pointer p-1 text-muted-foreground hover:text-primary" title="自定义快捷导航" aria-label="自定义快捷导航"><Settings2 :size="17"/></summary>
          <div class="card-box absolute right-0 p-2 w-48 shadow-lg"><label class="flex px-2 py-2 gap-2 rounded-md hover:bg-accent" v-for="item in options" :key="item.key">
            <input type="checkbox" :checked="!hidden.includes(item.key)" @change="customize(item.key)"/>{{item.title}}
          </label></div>
        </details>
      </div>
    </div>
    <Card v-show="members.length>1" class="wb-roles gap-4">
      <CardHeader class="flex items-center justify-between gap-1">
        <CardTitle class="text-lg">同账号角色 <Badge variant="secondary">{{members.length}}</Badge></CardTitle>
        <VbenButton variant="link" size="sm" @click="choose" :disabled="pending">全部玩家<ChevronRight :size="15"/></VbenButton>
      </CardHeader>
      <CardContent class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 2xl:grid-cols-4 gap-2">
        <VbenButton variant="ghost" class="group h-auto gap-3 p-3 justify-start aria-pressed:bg-primary/10" v-for="member in visibleMembers" :key="member.id" :style="portrait(member)" type="button" :disabled="pending"
          :aria-pressed="member.id===role?.id" :title="member.name+' · '+target.display(member)"
          @click="switchTo(member.id)">
          <VbenAvatar class="size-10" src="assets/class-portraits.png" :dot="member.online"/>
          <span class="flex flex-col min-w-0 text-left gap-1 flex-1"><b class="font-medium truncate">{{member.name}}</b><span class="text-xs text-muted-foreground truncate">Lv.{{member.level}} · {{job(member)}}</span></span>
          <CircleCheck class="text-primary" v-if="member.id===role?.id" :size="16"/><ArrowRightLeft class="invisible group-hover:visible text-primary" v-else :size="15"/>
        </VbenButton>
      </CardContent>
      <div ref="memberHost" class="px-5 empty:hidden [&:has([hidden])]:hidden"></div>
    </Card>
  </div>
</template>
