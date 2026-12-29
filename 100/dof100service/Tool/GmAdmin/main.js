import { createApp, h, render } from 'vue';
import { addIcon } from '@iconify/vue';
import 'vxe-table/es/style.css';
import GmGrid from './GmGrid.vue';
import './theme.generated.css';
import '@vben-core/design/src/design-tokens/default.css';
import '@vben-core/design/src/design-tokens/dark.css';
import App from './App.vue';
import { useDebounceFn } from '@vueuse/core';
import { badgeVariants } from '@vben-core/shadcn-ui';
import NumberRange from './NumberRange.vue';
import SectionSwitch from './SectionSwitch.vue';
import GmToast from './GmToast.vue';
import GmPager from './GmPager.vue';
import GmMenu from './GmMenu.vue';
import GmModal from './GmModal.vue';
import GmConfirm from './GmConfirm.vue';
import BulkSwitch from './BulkSwitch.vue';

// The two hard-coded Element Plus icons in VbenLayout must also work on an offline host.
for (const [id,icon] of Object.entries(__GM_EP__)) addIcon('ep:'+id,icon);
const standalone = document.documentElement.hasAttribute('data-gm-widgets-only') ||
  document.querySelector('meta[name="gm-copy"][content="manage"]');
if (!standalone) {
  const entry = document.createElement('div');
  entry.id='gm-vben';
  document.body.classList.add('vben-gm');
  document.body.prepend(entry);
  window.GmUI.useDebounceFn = useDebounceFn;
  window.GmUI.badgeClass = badgeVariants({variant:'secondary'});
  for (const badge of document.querySelectorAll('.gm-status')) badge.classList.add(...window.GmUI.badgeClass.split(' '));
  const app = createApp(App);
  // Preserve the GM's #overview / #stackables deep links. Menu handles the select event itself.
  app.component('RouterLink', (props, {slots})=>slots.default({href:'#'+props.to}));
  app.mount(entry);
}

const widgets = { menu:GmMenu, grid:GmGrid, modal:GmModal, confirm: GmConfirm, bulk: BulkSwitch, pager: GmPager, toast: GmToast, sections: SectionSwitch, range: NumberRange };
window.GmUI.connectWidgets((type, host, props) => {
  render(type == null ? null : h(widgets[type], props), host);
});
