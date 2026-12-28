<script setup>
import { onMounted, shallowRef } from 'vue';
import { useMutationObserver } from '@vueuse/core';
import { Tabs, TabsList, TabsTrigger, TabsContent } from '@vben-core/shadcn-ui';
import {
  CalendarDays, ClipboardList, Gift, History, ListChecks, Megaphone,
  Monitor, ReceiptText, Settings2, ShieldCheck, SlidersHorizontal
} from '@lucide/vue';

// 每份表单只挂载一次。切换选项时保留其校验、未保存值、分页和事件监听。
const groups = shallowRef([]);
const getPanel = key => document.querySelector('#content > [data-panel="' + key + '"]');
function sectionTabs(key, label, tabs) {
  const host = getPanel(key);
  const panes = tabs.map(([name, icon, ...selectors]) => ({
    name, icon, nodes: selectors.map(selector => host.querySelector(selector)),
  }));
  return { key, host, label, panes };
}
function place(el, nodes) {
  if (el && !el.hasChildNodes()) el.append(...nodes);
}

// 窄屏下将长表的同一行按字段换行，保留原输入框和操作按钮。
const records = [...document.querySelectorAll('#ab-items, #pa-rewards, #pa-logs, #pa-ev-rows')];
function labelRows(body) {
  const labels = body.closest('table').tHead.rows[0].cells;
  for (const row of body.rows) {
    for (const cell of row.cells) {
      if (cell.colSpan === 1) cell.dataset.heading = labels[cell.cellIndex].textContent;
    }
  }
}
records.forEach(labelRows);
useMutationObserver(records, changes => {
  new Set(changes.map(change => change.target)).forEach(labelRows);
}, { childList: true });

// 批量清空与常用编辑分开，并将操作保留在原表单内。
function disclosure(parent, title, selector) {
  const nodes = parent.querySelectorAll(selector);
  const details = document.createElement('details');
  const summary = document.createElement('summary');
  const body = document.createElement('div');
  details.className = 'vs-details';
  summary.textContent = title;
  nodes[0].before(details);
  body.append(...nodes);
  details.append(summary, body);
}
onMounted(() => {
  for (const key of ['save-values','event-center','guild-hall','drop-rates','gifts','clears',
    'assist','hot-update','auction-bot','pickup-announce','self-loop']) {
    getPanel(key).classList.add('vs-settings');
  }
  groups.value = [
    sectionTabs('event-center', '活动配置', [
      ['活动开关', CalendarDays, '[aria-label="活动中心开关管理"]'],
      ['网吧特权', Monitor, '[aria-label="网吧特权管理"]'],
    ]),
    sectionTabs('auction-bot', '拍卖行机器人', [
      ['运行设置', SlidersHorizontal, '.ab-card:has(#ab-enabled)'],
      ['补货清单', ClipboardList, '.ab-card:has(#ab-items)'],
      ['运行日志', History, '.ab-card:has(#ab-logs)'],
    ]),
    sectionTabs('pickup-announce', '拾取播报', [
      ['播报设置', Megaphone, '.pa-card:has(#pa-enabled)', '.pa-card:has(#pa-template)'],
      ['拾取奖励', Gift, '.pa-card:has(#pa-rewards)'],
      ['最近播报', History, '.pa-card:has(#pa-logs)'],
      ['事件查询', ListChecks, '.pa-card:has(#pa-ev-rows)'],
    ]),
    sectionTabs('gifts', '赠送活动', [
      ['赠送活动', Gift, ':scope > .gm-column:not(.gm-gift-claims)', '.gm-gift-form'],
      ['领取记录', ReceiptText, '.gm-gift-claims'],
      ['创建角色上限', Settings2, '.gm-gift-limit'],
    ]),
    sectionTabs('clears', '通关管理', [
      ['通关记录', ListChecks, '.gm-clears'],
      ['播报与名单', ShieldCheck, '.gm-clear-rules'],
    ]),
  ];
  disclosure(getPanel('drop-rates'), '倍率与入场规则说明', '.drop-rate-help');
  disclosure(getPanel('event-center'), '活动范围与设置说明', '[aria-label="活动中心开关管理"] .ec-card-head');
  disclosure(getPanel('event-center'), '重置账号网吧进度', '.ec-progress-actions');
  disclosure(getPanel('clears'), '批量清理', '.gm-clears .gm-column-head .danger');
  disclosure(getPanel('auction-bot'), '补货与交易规则', '.ab-card > .hint');
  disclosure(getPanel('hot-update'), '账号与角色填写说明', '#hot-abyss-scope-help');
  for (const panel of getPanel('hot-update').querySelectorAll('[data-hot-panel]')) {
    disclosure(panel, '清空设置', 'button[id$="-clear-all"]');
  }
});
</script>

<template>
  <Teleport v-for="group in groups" :key="group.key" :to="group.host">
    <Tabs :default-value="group.panes[0].name" class="vs-tabs min-w-0 gap-4">
      <div class="vb-ui">
        <TabsList :aria-label="group.label" class="max-w-full h-auto flex-wrap justify-start">
          <TabsTrigger v-for="pane in group.panes" :key="pane.name" :value="pane.name"
            class="min-h-8 px-3 data-[state=active]:text-primary">
            <component :is="pane.icon" class="hidden sm:inline-block size-4"/>{{ pane.name }}
          </TabsTrigger>
        </TabsList>
      </div>
      <TabsContent v-for="(pane, i) in group.panes" :key="pane.name" :value="pane.name"
        class="min-w-0" force-mount>
        <div :ref="el => place(el, pane.nodes)" class="vs-pane" :data-vs="group.key+'-'+i"></div>
      </TabsContent>
    </Tabs>
  </Teleport>
</template>
