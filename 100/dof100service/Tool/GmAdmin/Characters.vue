<script setup>
import { ref, shallowRef } from 'vue';
import { useEventListener, useMutationObserver } from '@vueuse/core';
import { Badge, Card, Progress, Tabs, TabsContent, TabsList, TabsTrigger, VbenButton } from '@vben-core/shadcn-ui';
import { ChevronDown, Heart, HeartHandshake, Info, PackageOpen, Settings2, UserRound } from '@lucide/vue';

// 只读取业务控制器已渲染的数据。既有表单、角色校验、委托事件和请求均保留在原面板。
const find = selector => document.querySelector('#content ' + selector);
function mount(selector, position = 'beforebegin') {
  const target = find(selector);
  if (!target) return null;
  const slot = document.createElement('div');
  slot.className = 'vb-ui';
  target.insertAdjacentElement(position, slot);
  return slot;
}
function observe(selector, update, options = { childList: true }) {
  const node = find(selector);
  if (!node) return;
  useMutationObserver(node, () => update(node), options);
  update(node);
}
const text = selector => find(selector)?.textContent || '';

// 词条编辑、试衣间：窄屏保留同一批节点，切换时不清除未保存的属性和试穿。
const help = mount('#eo-status');
const equipment = mount('#eo-body', 'afterbegin');
const showHelp = ref(false);
const wardrobe = mount('.fitting-scene', 'afterend');
const worn = ref(0);
observe('#fitting-equipped', el => worn.value = el.querySelectorAll('button').length);
const switches = [
  { slot:equipment, panel:find('[data-panel=equip-options]'), label:'装备操作', names:['选择装备', '编辑词条'] },
  { slot:wardrobe, panel:find('[data-panel=wardrobe]'), label:'装扮操作', names:['装扮目录', '当前试穿'] },
].filter(item => item.slot);
const pages = ref(switches.map(() => 0));
function switchView(index, value) {
  pages.value[index] = value;
  switches[index].panel.dataset.pane = String(value);
}
switches.forEach((item, index) => {
  function choose(value) { switchView(index, value); }
  choose(0);
  if (item.slot === equipment) {
    useEventListener(find('#eo-list'), 'click', e => {
      if (item.slot.offsetWidth && e.target.closest('button')) choose(1);
    });
    useEventListener(find('#eo-search'), 'input', () => choose(0));
    useEventListener(find('#eo-category'), 'change', () => choose(0));
  }
  useEventListener(document, 'dnf100:character-selected', () => choose(0));
});

// 仓库的全选横跨两个空间，不能仅隐藏其中一个列表。收起独立的低频扩容表单。
const cargo = ['2', '12'].map(id => {
  const form = find('[data-cargo-tool="capacity-' + id + '"]');
  if (!form) return null;
  const slot = mount('[data-cargo-tool="capacity-' + id + '"]');
  slot.classList.add('vc-capacity');
  form.id ||= 'vc-expand-' + id;
  return { id, slot, form, label:form.querySelector('strong') };
}).filter(Boolean);
const capacity = ref({});
const vaultTitle = ref('');
observe('#cargo-vault-capacity-title', el => vaultTitle.value = el.textContent);
function toggleCapacity(tool) {
  capacity.value[tool.id] = !capacity.value[tool.id];
  tool.form.classList.toggle('vc-open', capacity.value[tool.id]);
}

const editor = mount('.wy-editor', 'afterbegin');
const preview = mount('.wy-preview', 'afterbegin');
const wyKind = ref('');
observe('.wy-kinds', el => {
  wyKind.value = el.querySelector('[data-wy-kind][aria-pressed=true]')?.textContent;
}, { subtree:true, attributeFilter:['aria-pressed'] });

// 佣兵的四份记录用真实 Tabs 分页。unmount-on-hide=false 确保隐藏的表格也能收到数据。
const mercenary = find('[data-panel=mercenary]');
const records = ['roles', 'runs', 'parties', 'records'].map(id => {
  const source = find('#mercenary-' + id);
  if (!source) return null;
  const node = source.closest('.qm-table') || source;
  const heading = node.previousElementSibling;
  heading.hidden = true;
  return { id, node, title:heading.textContent };
}).filter(Boolean);
const counts = ref({});
function labelRows(body) {
  const headers = body.closest('table').tHead.rows[0].cells;
  const rows = [...body.rows].filter(row => row.cells.length > 1);
  for (const row of rows) for (const cell of row.cells) {
    if (cell.tagName === 'TD' && !cell.querySelector('button'))
      cell.dataset.label = headers[cell.cellIndex].textContent;
  }
  return rows.length;
}
for (const record of records) {
  observe('#mercenary-' + record.id, el => {
    if (record.id === 'records') {
      counts.value.records = el.querySelectorAll('dt').length;
      return;
    }
    counts.value[record.id] = labelRows(el);
  });
}
function place(el, node) { if (el && node.parentElement !== el) el.append(node); }

const wedding = mount('#wedding-summary');
const marriage = shallowRef(null);
const weddingFields = [['婚姻状态',HeartHandshake], ['伴侣',UserRound], ['当前心意点',Heart]];
observe('#wedding-summary', el => {
  const points = text('#wedding-balance').split('/').map(Number);
  marriage.value = el.hidden ? null : {
    fields:[text('#wedding-state'), text('#wedding-partner'), text('#wedding-balance')],
    rate:points[1] ? Math.min(100, points[0] * 100 / points[1]) : 0,
  };
}, { childList:true, subtree:true, attributeFilter:['hidden'] });

// 按已渲染的业务状态筛选，不把“批量重置”改成仅对当前可见行生效。
const quota = mount('#quota-sections');
const batch = mount('.quota-actions', 'afterbegin');
const showBatch = ref(false);
const raid = ref(null);
const raidFilter = ref('all');
function filterRaid(key) {
  raidFilter.value = key;
  find('#quota-sections').dataset.filter = key;
}
observe('#quota-sections', el => {
  const total = el.querySelectorAll('tbody tr').length;
  if (!el.hidden) el.querySelectorAll('tbody').forEach(labelRows);
  raid.value = el.hidden || !total ? null : [
    ['all', '全部', total], ['limit', '已达上限', el.querySelectorAll('.raid-no-quota').length],
    ['active', '进行中', el.querySelectorAll('.quota-badge-active').length],
  ];
  if (!raid.value?.some(([key, , count]) => key === raidFilter.value && count)) filterRaid('all');
}, { childList:true, attributeFilter:['hidden'] });
observe('[data-legacy-raid-table] tbody', labelRows);

const benefits = mount('#premium-sheet', 'afterbegin');
const categories = shallowRef([]);
const category = ref('全部');
function selectCategory(name) {
  category.value = name;
  for (const group of find('#premium-table').tBodies)
    group.hidden = name !== '全部' && group.querySelector('th')?.textContent !== name;
}
observe('#premium-table', table => {
  const groups = [...table.tBodies].filter(group => group.rows.length);
  categories.value = ['全部', ...groups.map(group => group.querySelector('th').textContent)];
  selectCategory(categories.value.includes(category.value) ? category.value : '全部');
});
useEventListener(document, 'dnf100:character-selected', () => {
  if (quota) filterRaid('all');
  if (benefits) selectCategory('全部');
  showBatch.value = false;
});
</script>

<template>
  <Teleport v-if="help" :to="help">
    <VbenButton variant="link" size="sm" :aria-expanded="showHelp" @click="showHelp=!showHelp">
      <Info class="size-4" />支持范围
    </VbenButton>
  </Teleport>
  <Teleport v-for="(item,index) in switches" :key="item.label" :to="item.slot">
    <div class="vc-switch grid grid-cols-2 gap-1 rounded-lg bg-muted p-1" role="group" :aria-label="item.label">
      <VbenButton v-for="(name,n) in item.names" :key="name" type="button" class="h-10 gap-2"
        :variant="pages[index]===n?'outline':'ghost'" :aria-pressed="pages[index]===n"
        @click="switchView(index,n)">
        {{name}}<Badge v-if="item.slot===wardrobe && n" variant="secondary">{{ worn }} / 9</Badge>
      </VbenButton>
    </div>
  </Teleport>
  <Teleport v-for="tool in cargo" :key="tool.id" :to="tool.slot">
    <VbenButton type="button" variant="outline" class="gap-2 w-full" :aria-expanded="!!capacity[tool.id]"
      :aria-controls="tool.form.id" @click="toggleCapacity(tool)">
      <PackageOpen class="size-4" />{{tool.id==='12'?vaultTitle:tool.label.textContent}}<ChevronDown class="size-4" :class="{'rotate-180':capacity[tool.id]}"/>
    </VbenButton>
  </Teleport>
  <Teleport v-if="editor" :to="editor">
    <h3 class="mb-4 flex items-center gap-2 font-semibold text-base"><Settings2 class="size-4 text-primary"/>{{wyKind}}设置</h3>
  </Teleport>
  <Teleport v-if="preview" :to="preview">
    <h3 class="mb-4 flex items-center gap-2 font-semibold text-base"><PackageOpen class="size-4 text-primary"/>发放预览</h3>
  </Teleport>
  <Teleport v-if="mercenary" :to="mercenary">
    <Tabs class="vc-records" default-value="roles" :unmount-on-hide="false">
      <div class="vb-ui">
        <TabsList class="grid w-full h-auto grid-cols-2 sm:flex sm:w-fit" aria-label="佣兵记录">
          <TabsTrigger class="min-h-9 gap-2" v-for="tab in records" :key="tab.id" :value="tab.id">
            {{tab.title}}<Badge variant="secondary">{{counts[tab.id]}}</Badge>
          </TabsTrigger>
        </TabsList>
      </div>
      <TabsContent v-for="tab in records" :key="tab.id" :value="tab.id">
        <div :ref="el=>place(el,tab.node)"></div>
      </TabsContent>
    </Tabs>
  </Teleport>
  <Teleport v-if="wedding" :to="wedding">
    <div v-if="marriage" class="grid grid-cols-2 md:grid-cols-3 gap-3 mb-5">
      <Card v-for="([name,icon],index) in weddingFields" :key="name"
        class="gap-3 p-4 shadow-none min-w-0" :class="{'col-span-2 md:col-span-1':index===2}">
        <div class="flex gap-2 items-center text-sm text-muted-foreground">
          <component :is="icon" class="size-4 text-primary shrink-0"/>{{name}}
        </div>
        <div class="font-semibold text-lg break-all tabular-nums">{{marriage.fields[index]}}</div>
        <Progress v-if="index===2" :model-value="marriage.rate" class="h-1.5" aria-label="心意点占比"/>
      </Card>
    </div>
  </Teleport>
  <Teleport v-if="batch" :to="batch">
    <VbenButton variant="outline" type="button" :aria-expanded="showBatch" @click="showBatch=!showBatch">
      批量重置<ChevronDown class="size-4" :class="{'rotate-180':showBatch}"/>
    </VbenButton>
  </Teleport>
  <Teleport v-if="quota" :to="quota">
    <div v-if="raid" class="flex flex-wrap gap-1 py-2" role="group" aria-label="筛选副本">
      <VbenButton v-for="([key,label,count]) in raid" :key="key" class="gap-2 px-2" type="button"
        :variant="raidFilter===key?'secondary':'ghost'" :aria-pressed="raidFilter===key"
        :disabled="!count" @click="filterRaid(key)">{{label}}<Badge variant="outline">{{count}}</Badge>
      </VbenButton>
    </div>
  </Teleport>
  <Teleport v-if="benefits" :to="benefits">
    <div class="flex gap-1 flex-wrap pb-3" role="group" aria-label="契约分类">
      <VbenButton v-for="name in categories" :key="name" size="sm" type="button"
        :variant="category===name?'secondary':'ghost'" :aria-pressed="category===name"
        @click="selectCategory(name)">{{name}}</VbenButton>
    </div>
  </Teleport>
</template>
