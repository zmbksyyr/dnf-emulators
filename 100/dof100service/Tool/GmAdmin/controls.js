import { buttonVariants } from '@vben-core/shadcn-ui';
import { useDraggable, useEventListener } from '@vueuse/core';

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
export function decorate(root) {
  for (const button of root.querySelectorAll('button:not(.vb-control)')) {
    if (!button.matches(commands) || button.closest('.vb-ui,[data-panel=overview],table,[role=tablist],.gm-catalog-pager,.send-modes,#send-types,.gm-targets')) continue;
    const variant = button.matches(danger.join(',')) ? 'destructive' :
      button.matches(primary.join(',')) ? 'default' : 'outline';
    button.classList.add('vb-control','vp-command',...variants.get(variant));
  }
}
// 分隔条复用同一套拖动与键盘事件。业务页负责尺寸范围、单位转换和偏好保存。
export function connectResize(handle, {read, apply, save, reset, step, scale = () => Math.sign(step)}) {
  const axis = handle.getAttribute('aria-orientation') === 'vertical' ? 'x' : 'y';
  const keys = axis === 'x' ? ['ArrowLeft', 'ArrowRight'] : ['ArrowUp', 'ArrowDown'];
  let pointer, origin, initial, ratio;
  function finish(event) {
    if (pointer !== event.pointerId) return;
    pointer = undefined;
    save();
  }
  useDraggable(handle, {
    axis, draggingElement:handle,
    onStart(offset, event) {
      if (!event.isPrimary || pointer !== undefined) return false;
      handle.setPointerCapture(event.pointerId);
      pointer = event.pointerId;
      origin = (axis === 'x' ? event.clientX : event.clientY) - offset[axis];
      initial = read();
      ratio = scale();
    },
    onMove(position, event) {
      if (pointer === event.pointerId) apply(initial + (position[axis] - origin) * ratio);
    },
    onEnd:(_, event) => finish(event),
  });
  useEventListener(handle, 'lostpointercapture', finish);
  if (reset) useEventListener(handle, 'dblclick', reset);
  useEventListener(handle, 'keydown', event => {
    if (!keys.includes(event.key)) return;
    event.preventDefault();
    apply(read() + (event.key === keys[0] ? -step : step));
    save();
  });
}
export function connectControls() {
  window.GmTargets.connectResize(connectResize);
  window.GmLayout.connectResize(connectResize);
  const opened = event => decorate(event.target);
  document.addEventListener('gm:modal-open', opened, true);
  return ()=>document.removeEventListener('gm:modal-open', opened, true);
}
