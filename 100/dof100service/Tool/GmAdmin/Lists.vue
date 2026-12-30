<script setup>
import { onMounted, ref } from 'vue';
import { useEventListener, useMutationObserver } from '@vueuse/core';
import { Badge, VbenButton } from '@vben-core/shadcn-ui';
import { CircleHelp, RotateCcw, Search, Crosshair, Coins, PackageSearch } from '@lucide/vue';
import PageSections from './PageSections.vue';
import Dispatch from './Dispatch.vue';

const find = selector => document.querySelector(selector);
const byId = id => document.getElementById(id);
const [mail,quests,dungeon,query,accounts] = ['mail','quests','dungeon-rules','item-query','account-manager']
  .map(id => find('#content [data-panel="'+id+'"]'));

// 仅给新控件插入 Vue 挂载点。原查询表单、校验、权限和列表更新仍由各业务模块负责。
function outlet(element, position='beforeend', name='') {
  const slot = document.createElement('span');
  slot.className = 'vb-ui inline-flex items-center '+name;
  element.insertAdjacentElement(position, slot);
  return slot;
}
const filters = [
  { anchor:byId('qm-refresh'), fields:['#qm-search','#qm-grade','#qm-status'] },
  { anchor:byId('market-open-offer'), fields:['#market-item','#market-venue','#market-scope'], form:byId('market-filter') },
  { anchor:dungeon.querySelector('.dungeon-reload'), fields:['.dungeon-query','.dungeon-category','.dungeon-enterable','.dungeon-multi'] },
  { anchor:byId('am-refresh'), fields:['#am-search','#am-online-only'] }
];
quests.querySelector('.qm-toolbar').append(byId('qm-refresh'));
accounts.querySelector('.am-toolbar').append(byId('am-refresh'));
for (const group of filters) {
  group.slot = outlet(group.anchor,'beforebegin','vb-list-reset');
  group.fields = group.fields.map(find);
}
function reset({fields,form}) {
  for (const field of fields) {
    if (field.type==='checkbox') field.checked=false;
    else if (field instanceof HTMLSelectElement) field.selectedIndex=0;
    else field.value='';
  }
  // 任务状态的第一项是进行中，空值才表示全部。
  if (fields.includes(byId('qm-status'))) byId('qm-status').value='';
  if (form) form.requestSubmit();
  else fields[0].dispatchEvent(new Event('input',{bubbles:true}));
  fields[0].focus();
}
for (const [id,name] of [['qm-search','搜索任务名称或 ID'],['qm-grade','任务类型'],['qm-status','任务状态']])
  byId(id).setAttribute('aria-label',name);
const iconSlots = ['stack-query','mail-query','qm-search','am-search','iq-query'].map(id=>
  outlet(byId(id),'beforebegin','vb-list-search'));
const locationSlot = outlet(byId('am-refresh'),'afterend');
const selected = ref(false);
const target = () => { selected.value=!!window.DNF100GMContext.getCharacter(); };
useEventListener(document,'dnf100:characters-updated',target);
function locate() {
  byId('am-list').dispatchEvent(new Event('gm:locate-account'));
}

// 合并状态统计和过滤入口，保留原数字节点与跨页全选控件。
for (const [key,filter] of [['total','all'],['pending','pending'],['claimed','claimed']]) {
  const button = mail.querySelector('[data-mail-filter="'+filter+'"]');
  button.append(byId('mail-'+key+'-count'));
}
mail.querySelector('.mail-metrics').hidden=true;
mail.querySelector('.mail-manager-heading').prepend(mail.querySelector('.mail-filters'),mail.querySelector('.mail-manager-toolbar'));
const notes = [
  [query.querySelector('.iq-toolbar'),query.querySelector('.iq-note'),'统计口径'],
  [mail.querySelector('.mail-heading-actions'),mail.querySelector('.mail-footnote'),'删除说明'],
].map(([anchor,note,label],index)=>{
  note.id='vb-list-note-'+index;
  note.hidden=true;
  return {slot:outlet(anchor),note,label};
});
const expanded = ref([false,false]);
function toggleNote(note,index) {
  expanded.value[index]=!expanded.value[index];
  note.hidden=!expanded.value[index];
}

// 按当前筛选项更新收起时的摘要，批量对象提示始终由原发送逻辑更新。
const filterSummary = ref([]);
const summarySlot = outlet(byId('send-filter'),'beforeend','vb-list-filter-count');
function summarize() {
  filterSummary.value = [...byId('send-filters').querySelectorAll('select,input')]
    .filter(el=>el.value && !el.closest('.send-filter-line[hidden]'))
    .map(el=>el.selectedOptions?.[0]?.textContent || el.getAttribute('aria-label')+' '+el.value);
  byId('send-filter').title=filterSummary.value.join(' · ');
}
useEventListener(byId('stack-search'),'change',summarize);
useMutationObserver(byId('send-filter'),summarize,{attributes:true,attributeFilter:['class','aria-expanded']});

// 上架时就能核对总价，不修改原单价、数量或提交逻辑。
const offer = byId('market-offer');
const amountSlot = outlet(byId('market-submit-offer'),'beforebegin');
const amount = ref('');
function totalPrice() {
  const count=byId('market-offer-count').valueAsNumber;
  const price=byId('market-price').valueAsNumber;
  amount.value=count>0 && price>0 && Number.isSafeInteger(count*price) ? (count*price).toLocaleString('zh-CN') : '';
}
useEventListener(offer,['input','change'],totalPrice);
useMutationObserver(offer,totalPrice,{attributes:true,attributeFilter:['hidden']});

// 查询面板保留当前各组 VXE 表格和分页，切换分组无需重新取数。
const reports = [
  {root:byId('iq-result'), names:['持有角色','账号金库','邮件附件']},
  {root:byId('iq-gold-result'), names:['账号汇总','角色明细']}
].map(({root,names})=>({
  root,
  tables:[...root.querySelectorAll('.iq-table-wrap')].map((table,i)=>{
    const title=table.previousElementSibling;
    const empty=table.nextElementSibling;
    title.hidden=true;
    table.setAttribute('aria-label',title.textContent);
    return {name:names[i],nodes:empty?.matches('.iq-empty')?[table,empty]:[table]};
  })
}));
const emptySlot = outlet(byId('iq-status'),'afterend','vb-list-empty');

onMounted(()=>{target(); summarize();});
</script>

<template>
  <Dispatch />
  <Teleport v-for="(to,i) in iconSlots" :key="i" :to="to">
    <Search aria-hidden="true" class="size-4 text-muted-foreground"/>
  </Teleport>
  <Teleport v-for="({slot},i) in filters" :key="i" :to="slot">
    <VbenButton type="button" variant="outline" @click="reset(filters[i])">
      <RotateCcw class="size-4"/>重置
    </VbenButton>
  </Teleport>
  <Teleport :to="locationSlot">
    <VbenButton type="button" variant="ghost" :disabled="!selected" @click="locate">
      <Crosshair class="size-4"/>定位当前角色
    </VbenButton>
  </Teleport>
  <Teleport v-for="({slot,note,label},i) in notes" :key="label" :to="slot">
    <VbenButton variant="ghost" type="button" :aria-controls="note.id" :aria-expanded="expanded[i]" @click="toggleNote(note,i)">
      <CircleHelp class="size-4"/>{{label}}
    </VbenButton>
  </Teleport>
  <Teleport :to="summarySlot">
    <Badge v-if="filterSummary.length" class="ml-1 px-1.5 tabular-nums">{{filterSummary.length}}</Badge>
  </Teleport>
  <Teleport :to="amountSlot">
    <Badge v-if="amount" variant="secondary" class="gap-1.5 py-1.5 tabular-nums" role="status">
      <Coins class="size-4"/>总价 {{amount}} 金币
    </Badge>
  </Teleport>
  <Teleport :to="emptySlot">
    <div class="flex flex-col items-center gap-3 px-4 py-12 text-center text-sm text-muted-foreground">
      <PackageSearch class="size-10 text-primary" :stroke-width="1.5"/>
      <strong class="text-base font-medium text-foreground">查询全服物品与金币</strong>
      <span>输入物品名称或 ID 查看持有情况，或点击「查询金币」查看账号汇总。</span>
    </div>
  </Teleport>
  <Teleport v-for="report in reports" :key="report.root.id" :to="report.root">
    <PageSections class="vb-list-tabs" label="明细分类" :panes="report.tables"/>
  </Teleport>
</template>
