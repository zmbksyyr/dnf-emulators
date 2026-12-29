import { onMounted, onUnmounted, watch } from 'vue';
import { connectControls, decorate } from './controls.js';

const classes = {overview:'vb-dashboard', list:'vb-list', settings:'vs-settings', character:'vc-page'};
const panelOf = id => document.querySelector('#content > [data-panel="'+id+'"]');

// 业务层继续持有其唯一的 DOM、提交和校验。只在首次打开时装配对应页面的命令。
export function usePanels(current) {
  const {pages} = window.GmUI;
  const ready = new Set();
  for (const [id,config] of Object.entries(pages)) {
    const el = panelOf(id);
    el.dataset.view = config.view;
    el.classList.add(classes[config.view]);
    el.setAttribute('role','region');
    el.setAttribute('aria-label',GmNavigation.routes.get(id)?.dataset.gmTitle || id);
  }
  let stop;
  onMounted(()=>{
    const off=connectControls();
    const release=watch(current,id=>{
      const el = panelOf(id);
      if (!el) return;
      if (!ready.has(el)) {
        decorate(el);
        ready.add(el);
      }
    },{immediate:true,flush:'post'});
    stop=()=>{release(); off();};
  });
  onUnmounted(()=>stop?.());
}
