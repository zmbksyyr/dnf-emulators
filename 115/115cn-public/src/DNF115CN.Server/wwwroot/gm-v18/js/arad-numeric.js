'use strict';
// Presentation only: the source control, validation and submit handler remain authoritative.
window.GmNumeric = (() => {
  const inline = new WeakMap(), buttons = new WeakMap();
  const dialog = document.createElement('dialog');
  dialog.className = 'arad-number-dialog';
  dialog.setAttribute('aria-labelledby','arad-number-title');
  dialog.innerHTML = '<form><header class="arad-dialog-head"><h2 id="arad-number-title">调整数值</h2><button type="button" data-cancel aria-label="关闭数值编辑">×</button></header><p class="hint">应用后回到原表单，确认其他选项再保存。</p><label>目标数值<input type="number" id="arad-number-value" required></label><p class="arad-number-error" role="status"></p><footer class="arad-dialog-actions"><button type="button" class="secondary" data-cancel>取消</button><button type="submit">应用数值</button></footer></form>';
  document.body.append(dialog);
  const draft = dialog.querySelector('input');
  let source = null, owner = null;
  const label = input => input.getAttribute('aria-label') || input.labels?.[0]?.childNodes[0]?.textContent?.trim() || input.closest('form')?.querySelector('h3')?.textContent || '调整数值';
  function limits(input) {
    const min = input.min === '' ? 0 : Number(input.min), max = Number(input.max);
    if (input.max === '' || !Number.isFinite(min) || !Number.isFinite(max) || max <= min) return null;
    return {min,max,step:input.step === 'any' ? .01 : Number(input.step)||1};
  }
  function enhance(input) {
    const bounds = limits(input);
    if (!bounds) return;
    if(!input.hasAttribute('aria-label'))input.setAttribute('aria-label',label(input));
    if (input.closest('dialog')) {
      if(buttons.has(input)){buttons.get(input).remove();buttons.delete(input);}
      if (inline.has(input)) { inline.get(input)(); return; }
      const box = document.createElement('div'); box.className = 'arad-range';
      const range = document.createElement('input'); range.type = 'range'; range.setAttribute('aria-label',label(input)+'滑块');
      const scale = document.createElement('div'); scale.className='arad-range-scale';
      const presets = document.createElement('div'); presets.className='arad-presets';
      box.append(range,scale,presets);
      (input.closest('label') || input).after(box);
      let signature = '';
      const assign = value => { input.value=String(value); input.dispatchEvent(new Event('input',{bubbles:true})); input.dispatchEvent(new Event('change',{bubbles:true})); };
      function sync() {
        const b=limits(input); if(!b){box.hidden=true;return;} box.hidden=false;
        range.min=String(b.min);range.max=String(b.max);range.step=String(b.step);range.disabled=input.disabled||input.readOnly;
        range.value=input.value;
        const ratio=Math.min(1,Math.max(0,(Number(input.value)-b.min)/(b.max-b.min)));
        range.style.setProperty('--range-fill',`${ratio*100}%`);
        if(signature!==JSON.stringify(b)) {
          signature=JSON.stringify(b);scale.replaceChildren();presets.replaceChildren();
          for(const value of [b.min,b.max]){const span=document.createElement('span');span.textContent=value.toLocaleString('zh-CN');scale.append(span);}
          const align=value=>Number((b.min+Math.floor((value-b.min)/b.step)*b.step).toFixed(8));
          const values=[...new Set([b.min,...[100,1000,10000].filter(v=>v>b.min&&v<b.max),b.max].map(align))].slice(0,5);
          for(const value of values){const button=document.createElement('button');button.type='button';button.textContent=value.toLocaleString('zh-CN');button.onclick=()=>assign(value);presets.append(button);}
        }
        presets.querySelectorAll('button').forEach(button=>button.disabled=range.disabled);
      }
      inline.set(input,sync);range.oninput=()=>assign(range.value);input.addEventListener('input',sync);input.addEventListener('change',sync);sync();
    } else {
      if(buttons.has(input)){const disabled=input.disabled||input.readOnly;if(buttons.get(input).disabled!==disabled)buttons.get(input).disabled=disabled;return;}
      const button=document.createElement('button');button.type='button';button.className='arad-number-open secondary';button.textContent='滑块调整';button.setAttribute('aria-label','滑块调整：'+label(input));
      button.onclick=()=>open(input);input.after(button);buttons.set(input,button);button.disabled=input.disabled||input.readOnly;
    }
  }
  function open(input) {
    if(input.disabled||input.readOnly||!input.isConnected)return;
    source=input;owner=window.DNF110GMContext?.getCharacter()?.id;
    dialog.querySelector('h2').textContent=label(input);
    for(const name of ['min','max','step'])draft[name]=input[name];
    draft.value=input.value;dialog.querySelector('[role=status]').textContent='';enhance(draft);dialog.showModal();draft.focus();
  }
  dialog.querySelectorAll('[data-cancel]').forEach(button=>button.onclick=()=>dialog.close());
  dialog.querySelector('form').onsubmit=event=>{
    event.preventDefault();
    if(!source?.isConnected||source.disabled||source.readOnly||owner!==window.DNF110GMContext?.getCharacter()?.id){dialog.close();return;}
    for(const name of ['min','max','step'])draft[name]=source[name];
    if(!draft.reportValidity())return;
    source.value=draft.value;source.dispatchEvent(new Event('input',{bubbles:true}));source.dispatchEvent(new Event('change',{bubbles:true}));
    const target=source;dialog.close();target.focus();
  };
  document.addEventListener('dnf110:character-selected',()=>{if(dialog.open&&owner!==window.DNF110GMContext?.getCharacter()?.id)dialog.close();});
  dialog.addEventListener('close',()=>{source=null;});
  let queued=false;
  function scan(){queued=false;document.querySelectorAll('input[type=number]').forEach(enhance);}
  new MutationObserver(records=>{
    if(records.every(r=>r.target.closest?.('.arad-range')))return;
    if(!queued){queued=true;requestAnimationFrame(scan);}
  }).observe(document.body,{subtree:true,childList:true,attributes:true,attributeFilter:['min','max','step','disabled','readonly','open']});
  scan();return {enhance,open};
})();
