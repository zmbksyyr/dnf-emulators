<script setup>
import { computed, markRaw, ref } from 'vue';
import { useResizeObserver, useWindowSize } from '@vueuse/core';
import { VxeGrid } from 'vxe-table';

const props = defineProps({host:Object, headings:Array, records:Array, empty:[String,Object], offset:Number});
const host = props.host;
const grid = ref(null);
const options = host.dataset;
const expandable = 'expand' in options;
const selector = options.headerControl && document.getElementById(options.headerControl)?.closest('label');
const widths = options.widths?.split('|').map(Number) ?? [];
const compactWidths = options.compactWidths?.split('|').map(Number);
const thresholds = options.hideBelow?.split('|').map(Number) ?? [];
const breaks = [...new Set(thresholds.filter(Boolean))].sort((a,b)=>a-b);
const available = ref(host.clientWidth);
if (breaks.length || options.fillOffset) useResizeObserver(host,([entry])=>{
  if (entry.contentRect.width > 0) available.value = entry.contentRect.width;
});
const size = options.fillOffset && useWindowSize();
const height = computed(()=>size && available.value>800 ? Math.max(300,size.height.value-Number(options.fillOffset)) : undefined);
// 只在跨越断点时更新 VXE 的列配置。拖动侧栏时沿用同一批可编辑节点。
const breakpoint = computed(()=>breaks.find(n=>available.value<=n) ?? Infinity);
const columns = computed(()=>{
  const titles = ['序号',...props.headings];
  const layout = compactWidths && breakpoint.value===breaks[0] ? compactWidths : widths;
  return titles.map((title,i)=>{
    const field = 'c' + (i - 1);
    const visible = !thresholds[i] || thresholds[i]<breakpoint.value;
    const width = layout[i] || undefined;
    const minWidth = i === 0 ? 50 : (title==='操作' ? 138 : Math.max(84,title.length * 14 + 22));
    if (!i) return {type:'seq',title,width:width || 50,align:'center',className:options.seqClass};
    const expand = expandable && i===titles.length-1;

    return {field,title,width,visible,type:expand?'expand':undefined,minWidth:width ? undefined : minWidth,slots:{default:'cell',header:'heading',...(expand?{content:'detail'}:{})}};
  });
});
// 仅构建当前页的行。表单节点与业务数据不参与 Vue 深度代理，事件处理器始终绑定原节点。
let generation = 0;
const data = computed(()=>{
  const id = ++generation;
  return props.records.map((record,i)=>markRaw({
    key:id+'_'+i, meta:Array.isArray(record) ? {cells:record} : record
  }));
});
const indexOf = column => Number(column.field.slice(1));
function put(el, value) {
  if (Array.isArray(value)) el.replaceChildren(...value.filter(v=>v!=null));
  else if (value instanceof Node) el.replaceChildren(value);
  else el.textContent = value ?? '';
}
function apply(el, meta) {
  if (meta.className) el.classList.add(...meta.className.trim().split(/\s+/));
  if (meta.dataset) Object.assign(el.dataset,meta.dataset);
  if (meta.attrs) for (const [name,value] of Object.entries(meta.attrs)) el.setAttribute(name,value);
  for (const key in meta) if (key.startsWith('on') && typeof meta[key]==='function') el[key]=meta[key];
  meta.mount?.(el);
}
function fill(el, {value:[row,column], oldValue}) {
  if (oldValue && oldValue[0] === row && oldValue[1] === column) return;
  const i = indexOf(column), cell = row.meta.cells[i], td = el.closest('td');
  if (!td) return;
  if (i===0) {
    const tr = td.parentElement;
    tr.firstElementChild.dataset.column = '序号';
    apply(tr,row.meta);
    if (row.meta.expand) row.meta.toggleExpand = () => {
      const open = !grid.value.isRowExpandByRow(row);
      grid.value.setRowExpand(row,open);
      row.meta.expanded(open);
    };
    if (row === data.value[0]) queueMicrotask(()=>host.dispatchEvent(new Event('gm:grid-ready')));
  }
  const label = column.title;
  Object.assign(td.dataset,{heading:label,column:label,label});
  if (cell && typeof cell === 'object' && 'content' in cell && !(cell instanceof Node)) {
    apply(td,cell);
    put(el,cell.content);
  } else put(el,cell);
}
const vCell = {mounted:fill,updated:fill};
const vContent = {mounted:(el,{value})=>put(el,value),updated:(el,{value,oldValue})=>{if(value!==oldValue)put(el,value)}};
function detail(row) {
  return row.content ??= row.meta.expand();
}
</script>
<template>
  <VxeGrid ref="grid" :max-height="height" :columns="columns" :data="data" :row-config="{keyField:'key',useKey:true,isHover:true}"
    :seq-config="{startIndex:offset}" :expand-config="{showIcon:false}"
    :virtual-x-config="{enabled:false}" :virtual-y-config="{enabled:false,scrollToTopOnChange:expandable}" :animat="false"
    :show-overflow="false" :auto-resize="true" stripe size="small" border="inner">
    <template #heading="{column}">
      <span v-if="selector && indexOf(column)===0" v-content="selector" />
      <span v-else>{{ column.title }}</span>
    </template>
    <template #detail="{row}"><div v-content="detail(row)" /></template>
    <template #cell="{row,column}">
      <span v-cell="[row,column]" class="gm-cell-slot" />
    </template>
    <template #empty><span v-content="empty" /></template>
  </VxeGrid>
</template>
