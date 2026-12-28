import { createApp } from 'vue';
import { addIcon } from '@iconify/vue';
import './theme.generated.css';
import '@vben-core/design/src/design-tokens/default.css';
import '@vben-core/design/src/design-tokens/dark.css';
import App from './App.vue';

// The two hard-coded Element Plus icons in VbenLayout must also work on an offline host.
for (const [id,icon] of Object.entries(__GM_EP__)) addIcon('ep:'+id,icon);
const entry = document.createElement('div');
entry.id='gm-vben';
document.body.classList.add('vben-gm');
document.body.prepend(entry);
const app = createApp(App);
// Preserve the GM's #overview / #stackables deep links. Menu handles the select event itself.
app.component('RouterLink', (props, {slots})=>slots.default({href:'#'+props.to}));
app.mount(entry);
