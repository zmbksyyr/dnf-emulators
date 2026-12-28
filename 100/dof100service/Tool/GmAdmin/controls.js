import { buttonVariants } from '@vben-core/shadcn-ui';

// 给沿用原提交控制器的命令按钮应用 Vben 变体。物品、装备格、筛选标签和表格行保留专用状态。
const primary = [
  '[type=submit]', '.primary', '.write', '#market-open-offer', '#ab-save-config', '#ab-save-items',
  '#ec-pcroom-save', '#pa-save', '#pa-rw-save', '#hot-saint-save', '#iq-search', '#pa-ev-query',
  '#ab-item-search-btn','#eo-save', '#sv-save', '#gh-save', '#gr-save', '#equipment-send',
  '#wy-send', '#fitting-grant', '#setup-save', '#batch-send', '#folder-select',
];
const danger = [
  '.danger', '#ec-restore-defaults', '#ab-delist-all', '#mail-delete-confirm', '#mail-delete-selected',
  '#batch-delete', '[id$="-clear-all"]', '[id$="-delete-scope"]',
];
const commands = [
  ...primary, ...danger, '.secondary', '[id$="-refresh"]', '[id$="-reload"]', '[id$="-cancel"]',
  '[id$="-reset"]', '[id$="-undo"]', '[id$="-add"]', '.gm-column-head > button',
  '.gm-gift-actions button','.ec-toolbar > button', '.mail-confirm-actions button',
  '.mail-dialog-footer button','.progression-footer button','.ab-actions button','.pa-actions button',
  '#qm-select-page', '#qm-clear','#wy-max','#fitting-worn','#setup-browse','#ab-restock',
].join(',');
const variants = new Map(['default','destructive','outline'].map(variant =>
  [variant, buttonVariants({variant}).split(' ')]));
function decorate(root) {
  for (const button of root.querySelectorAll('button:not(.vb-control)')) {
    if (!button.matches(commands) || button.closest('.vb-ui,[data-panel=overview],table,[role=tablist],.gm-catalog-pager,.send-modes,#send-types,.gm-targets')) continue;
    const variant = button.matches(danger.join(',')) ? 'destructive' :
      button.matches(primary.join(',')) ? 'default' : 'outline';
    button.classList.add('vb-control','vp-command',...variants.get(variant));
  }
}
export function connectControls() {
  decorate(document.getElementById('content'));
  // 部分对话框第一次使用时才会创建。用原生 open 事件处理，避免每次刷新整张物品表都扫描一遍。
  document.addEventListener('beforetoggle', event => {
    if (event.target instanceof HTMLDialogElement && event.newState==='open') decorate(event.target);
  }, true);
}
