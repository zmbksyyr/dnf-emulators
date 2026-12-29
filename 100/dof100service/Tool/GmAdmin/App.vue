<script setup>
import { usePanels } from './usePanels.js';
import Workspace from './Workspace.vue';
import PageFrame from './PageFrame.vue';
import Lists from './Lists.vue';
import Characters from './Characters.vue';
import SettingsPages from './Settings.vue';
import { computed, ref, nextTick, onMounted, watch } from 'vue';
import { useMediaQuery } from '@vueuse/core';
import { VbenAdminLayout } from '@vben-core/layout-ui';
import { Menu } from '@vben-core/menu-ui';
import { TabsView } from '@vben-core/tabs-ui';
import { Breadcrumb, BreadcrumbList, BreadcrumbItem, BreadcrumbPage, BreadcrumbSeparator,
  Input, VbenDropdownMenu, VbenIconButton, buttonVariants } from '@vben-core/shadcn-ui';
import { Swords, Users, Package, ScrollText, Settings, Star, Search, Sun, Moon,
  Layers, Send, ChartNoAxesColumn, ChevronDown, Ellipsis, LayoutDashboard, Boxes,
  Shield, BookOpen, Sparkles, Archive, Mail, RefreshCw, CircleUserRound, PanelLeftClose, PanelLeftOpen,
  Heart, Database, Shirt, Store, Map, SlidersHorizontal, Trophy, Megaphone,
  Gift, Calendar, Castle, WandSparkles, Coins, Flame, Bot, UserRoundCheck, Globe } from '@lucide/vue';

const { routes, nav, groups, contextual, aliases, pinned, tabs, active, read, save, syncPins } = window.GmNavigation;
const liveWorkspace = !window.GmCopy?.active;
const definitions = GmUI.pages;
const current = ref(active), open = ref(tabs), favorites = ref(pinned);
if (liveWorkspace) usePanels(current);
const density = ref(read('gm-table-density','compact')==='normal' ? 'normal':'compact');
watch(density,value=>{
  document.documentElement.dataset.gmDensity=value;
  save('gm-table-density',value);
},{immediate:true});
const mobile = useMediaQuery('(max-width: 999px)');
const phone = useMediaQuery('(max-width: 760px)');
const collapsed = ref(read('gm-vben-collapse', false));
const theme = ref(document.documentElement.dataset.theme);
const query = ref(''), search = ref(null);
const header = ref(null), content = ref(null);
const toolHeader = document.querySelector('.tool-header');
const main = document.querySelector('.arad-main');
const title = key => routes.get(key)?.dataset.gmTitle || key;
const icons = {people:Users, items:Package, dungeon:Swords, server:Settings, pinned:Star,
  overview:LayoutDashboard, stackables:Send, cargo:Archive, mail:Mail, quests:ScrollText,
  'account-manager':CircleUserRound, 'equip-options':Sparkles, 'drop-rates':ChartNoAxesColumn,
  'item-query':Boxes, premiums:Shield, 'raid-progress':BookOpen, wedding:Heart, mercenary:UserRoundCheck,
  'save-values':Database,wardrobe:Shirt,market:Store,weiyang:Map,'dungeon-rules':SlidersHorizontal,
  clears:Trophy,'pickup-announce':Megaphone,gifts:Gift,'event-center':Calendar,'guild-hall':Castle,
  assist:WandSparkles,'self-loop':Coins,'hot-update':Flame,'auction-bot':Bot,'channel-manager':Globe};
const item = path => ({name:title(path), path, icon:icons[path] || Layers});
const searchTerm = computed(()=>query.value.trim().toLowerCase());
const menus = computed(()=>{
  if (searchTerm.value) return [...routes.keys()].filter(id=>
    [id,title(id),aliases[id]].join(' ').toLowerCase().includes(searchTerm.value)).map(item);
  const list = favorites.value.map(item);
  for (const [path,name,ids] of groups) {
    const children = ids.filter(id=>routes.has(id) && !favorites.value.includes(id)).map(item);
    if (children.length) list.push({path,name,icon:icons[path],children});
  }
  return list;
});
const tabList = computed(()=>open.value.map(key=>({key,path:key,fullPath:key,name:key,
  meta:{title:title(key),icon:icons[key] || Layers,affixTab:key==='overview',tabClosable:key!=='overview'}})));
const defaultGroups = computed(()=>groups.filter(([, , ids])=>ids.includes(current.value)).map(([path])=>path));
const category = computed(()=>current.value==='overview'?'工作台':groups.find(([, , ids])=>ids.includes(current.value))?.[1] || '资产与装备');
const favorite = computed(()=>favorites.value.includes(current.value));
function pin() {
  const id = current.value;
  favorites.value = favorite.value ? favorites.value.filter(k=>k!==id) : [...favorites.value,id];
}
watch(favorites, syncPins, {immediate:true});
watch(collapsed, value=>save('gm-vben-collapse',value));
watch(theme,value=>{
  const html=document.documentElement;
  html.dataset.theme=value;
  html.classList.toggle('dark',value==='dark');
  html.classList.toggle('light',value==='light');
  try { localStorage.setItem('gm-arad-theme',value); } catch {}
}, {immediate:true});
const toggle = () => document.querySelector('#gm-vben [data-layout-action="toggle-sidebar"]');
function dismiss() { document.querySelector('#gm-vben [data-layout-region="sidebar-mask"]')?.click(); }
function go(id) { routes.get(id)?.click(); }
function remember() { save('gm-work-tabs.v1',{tabs:open.value,active:current.value}); }
function select(id) {
  if (!routes.has(id)) return;
  if (!open.value.includes(id)) open.value.push(id);
  current.value=id;
  query.value='';
  document.querySelector('#send-mail').hidden=id==='stackables';
  dismiss();
  remember();
}
function remove(keys,id) {
  const at = open.value.indexOf(id);
  open.value=open.value.filter(k=>k==='overview'|| !keys.includes(k));
  if (!open.value.includes(current.value)) go(open.value.includes(id) ? id : open.value[at] || open.value.at(-1));
  else remember();
}
function tabOptions({key}) {
  const ids=open.value, index=ids.indexOf(key);
  return [['关闭当前',[key]],['关闭左侧',ids.slice(0,index)],['关闭右侧',ids.slice(index+1)],
    ['关闭其他',ids.filter(k=>k!==key)],['关闭全部',ids]].map(([text,keys])=>({
      key:text,text,label:text,value:text,disabled:!keys.some(k=>k!=='overview'),handler:()=>remove(keys,key)
    }));
}
const more = ref([]);
function documentRefresh() { document.getElementById('refresh').click(); }
function expandTargets() { document.getElementById('gm-target-pin').click(); }
function actions() {
  const buttons=[...toolHeader.querySelectorAll('button:not(#refresh)')].filter(b=>!b.hidden&&!b.matches('.arad-character-open')&&!b.getClientRects().length);
  const art=document.getElementById('gm-art-open');
  if (art && !art.getClientRects().length) buttons.push(art);
  const actionIcons = {'gm-transfer-open':Archive,'gm-log-toggle':ScrollText,'gm-art-open':Layers,
    'gm-favorites-open':Star,'send-mail':Send,'setup-open':Settings};
  more.value=buttons.filter(b=>!b.closest('label') && b.textContent.trim()).map((b,index)=>({
    value:b.id || String(index),icon:actionIcons[b.id],label:b.textContent.trim(),disabled:b.disabled,handler:()=>b.click()
  }));
  if (phone.value && !contextual.includes(current.value)) more.value.push({
    value:'pin',icon:Star,label:favorite.value?'移出常用功能':'加入常用功能',handler:pin
  });
  more.value.push({value:'density',icon:SlidersHorizontal,label:density.value==='compact'?'常规行距':'紧凑行距',
    handler:()=>{density.value=density.value==='compact'?'normal':'compact';}});
  more.value.push({value:'motion',icon:Sparkles,label:document.documentElement.dataset.motion==='off'?'开启动效':'关闭动效',
    handler:()=>{
      const root=document.documentElement;
      root.dataset.motion=root.dataset.motion==='off'?'on':'off';
      try {localStorage.setItem('gm-arad-motion',root.dataset.motion)} catch {}
    }});
}
async function findFeature() {
  if (mobile.value && !search.value) toggle()?.click();
  else if (!mobile.value) collapsed.value=false;
  await nextTick();
  search.value?.$el?.focus();
}
onMounted(()=>{
  // 仅移动一次 DOM。切页、折叠菜单和改变宽度均不重建游戏表单和当前角色。
  header.value.append(toolHeader);
  // 老表单仍由自己的控制器提交。复用 Vben 的按钮变体和卡片，不复制点击处理。
  if (!liveWorkspace) for (const el of document.querySelectorAll('#content [data-panel]:not([data-panel="overview"])')) {
    el.classList.add('card-box');
  }
  for (const el of document.querySelectorAll([
    '.arad-character-open','#gm-favorites-open','#send-mail','#gm-target-online','#gm-target-pin',
    '.arad-value-dialog .arad-dialog-actions button','#stack-search > button','#stack-reset',
    '.wb-back','.inventory-heading>button','#inventory-refresh'
  ].join(','))) {
    const primary=el.matches('#send-mail, [type=submit]');
    el.classList.add('vb-control',...buttonVariants({variant:primary?'default':'outline'}).split(' '));
  }
  content.value.append(main);

  document.getElementById('search').placeholder='账号、角色或 ID';
  toggle()?.setAttribute('aria-label','打开功能导航');
  document.querySelector('.vb-more button').setAttribute('aria-label','更多操作');
  document.querySelector('#gm-work-tabs-manage button').setAttribute('aria-label','页签管理');
  nav.addEventListener('click',e=>select(e.target.closest('[data-tab]')?.dataset.tab));
  document.addEventListener('keydown',e=>{
    if (e.key==='Escape') dismiss();
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase()==='k') {
      e.preventDefault();
      findFeature();
    }
  });
  if (document.getElementById('tool-page').value!==active) go(active);
  else select(active);
  actions();
});
</script>

<template>
  <VbenAdminLayout v-model:sidebar-collapse="collapsed" :is-mobile="mobile"
    :sidebar-logo-visible="true" :sidebar-width="mobile?260:218" :header-height="mobile?54:56"
    :tabbar-height="open.length>1?40:0" :sidebar-theme="theme" :header-theme="theme"
    :sidebar-draggable="false" :sidebar-fixed-button="false" :sidebar-expand-on-hover="true"
    :sidebar-collapsed-button="!mobile" @toggle-sidebar="collapsed=!collapsed">
    <template #logo>
      <button class="vb-logo" title="阿拉德管理局" @click="go('overview')">
        <span><Swords :size="19"/></span>
        <strong v-if="mobile || !collapsed">阿拉德管理局</strong>
      </button>
    </template>
    <template #menu>
      <div class="vb-navigation" aria-label="功能导航">
        <div v-if="mobile || !collapsed" class="vb-search">
          <Search :size="16"/>
          <Input ref="search" v-model="query" class="pl-8" placeholder="查找功能"
            aria-label="查找功能" aria-keyshortcuts="Control+k" type="search" @keydown.esc="query=''"
            @keydown.enter.prevent="!$event.isComposing && searchTerm && go(menus[0]?.path)" />
          <kbd v-if="!mobile&&!query">Ctrl K</kbd>
        </div>
        <VbenIconButton v-else aria-label="查找功能" @click="findFeature"><Search :size="17"/></VbenIconButton>
        <Menu v-if="menus.length" :key="!!searchTerm" :menus="menus" :theme="theme"
          :accordion="false" :collapse="!mobile && collapsed" :default-openeds="favorite?[]:defaultGroups"
          :default-active="current" :rounded="true" @select="go"/>
        <p v-else class="vb-none">没有匹配的功能</p>
      </div>
    </template>
    <template #header>
      <div class="vb-bar" :data-page="current">
        <VbenIconButton v-if="!definitions[current]?.scope" id="gm-target-expand" title="展开账号与角色" aria-label="展开账号与角色"
          aria-controls="gm-targets" @click="expandTargets"><PanelLeftOpen :size="17"/></VbenIconButton>
        <Breadcrumb v-if="!mobile" class="ml-2 shrink-0">
          <BreadcrumbList>
            <BreadcrumbItem>{{category}}</BreadcrumbItem>
            <BreadcrumbSeparator/>
            <BreadcrumbItem><BreadcrumbPage>{{ title(current) }}</BreadcrumbPage></BreadcrumbItem>
          </BreadcrumbList>
        </Breadcrumb>
        <PageFrame v-if="liveWorkspace" :current="current" :title="title(current)" />
        <div ref="header" class="vb-header-slot"></div>
        <VbenIconButton class="vb-star" v-if="!phone && !contextual.includes(current)"
          :aria-pressed="favorite" :title="favorite?'移出常用':'加入常用'"
          :aria-label="(favorite?'移出常用':'加入常用')+' · '+title(current)" @click="pin">
          <Star :size="17" :fill="favorite?'currentColor':'none'"/>
        </VbenIconButton>
        <VbenIconButton aria-label="刷新" title="刷新" class="vb-refresh" @click="documentRefresh">
          <RefreshCw :size="17"/>
        </VbenIconButton>
        <VbenIconButton :aria-label="theme==='dark'?'切换浅色主题':'切换深色主题'" title="切换主题"
          @click="theme=theme==='dark'?'light':'dark'">
          <Sun v-if="theme==='dark'" :size="18"/><Moon v-else :size="18"/>
        </VbenIconButton>
        <div class="vb-more" @pointerdown.capture="actions" @focusin="actions" @keydown.capture="actions">
          <VbenDropdownMenu :menus="more"><Ellipsis aria-label="更多操作" :size="19"/></VbenDropdownMenu>
        </div>
      </div>
    </template>
    <template #tabbar>
      <nav :class="{'vb-single':open.length===1}" id="gm-work-tabs" aria-label="已打开的页面">
        <TabsView :tabs="tabList" :active="current" style-type="chrome" :show-icon="true"
          :middle-click-to-close="true" :draggable="false" :context-menus="tabOptions"
          @update:active="go" @close="id=>remove([id],id)" />
        <div id="gm-work-tabs-manage">
          <VbenDropdownMenu :menus="tabOptions({key:current})"><span>页签管理</span><ChevronDown :size="15"/></VbenDropdownMenu>
        </div>
      </nav>
    </template>
    <template #content><div ref="content" class="vb-content"></div></template>
  </VbenAdminLayout>
  <Teleport to="#gm-target-collapse"><PanelLeftClose :size="16"/></Teleport>
  <Teleport v-if="liveWorkspace" to=".arad-overview-side">
    <Workspace @go="go"/>
  </Teleport>
  <template v-if="liveWorkspace">
    <Lists />
    <Characters />
    <SettingsPages />
  </template>
</template>
