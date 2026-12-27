(() => {
  const button=document.createElement('button');button.type='button';button.textContent='仲裁者资格';
  document.querySelector('.header-actions').append(button);
  const dialog=document.createElement('dialog');dialog.className='progression-dialog';
  dialog.innerHTML='<form><h3>仲裁者账号资格</h3><p class="arb-owner"></p><p class="hint">资格作用于所选角色的整个账号；留空表示取消。保存后下次入场生效。</p><div class="arb-fields"></div><p class="arb-note"></p><p class="arb-status" role="status"></p><button type="submit">保存资格</button> <button type="button" class="arb-close secondary">关闭</button></form>';
  document.body.append(dialog);
  const keys=[['contractUntil','契约有效期'],['pcRoomUntil','PC房有效期'],['aradPassUntil','AradPass有效期']];
  for(const [key,label] of [...keys,['contractStoneReduction','契约雾核减免（GM策略，默认0）']]) {
    const l=document.createElement('label');l.textContent=label;const input=document.createElement('input');input.name=key;input.type=key==='contractStoneReduction'?'number':'datetime-local';
    if(input.type==='number'){input.min='0';input.step='1';input.required=true;}
    l.append(input);dialog.querySelector('.arb-fields').append(l);
  }
  let target=null, value=null;
  const status=dialog.querySelector('.arb-status'), form=dialog.querySelector('form');
  const getTarget=()=>window.DNF110GMContext?.getCharacter();
  async function load() {
    const r=await fetch('/api/characters/'+target+'/arbitrator');const data=await r.json();if(!r.ok)throw Error(data.error||'读取失败');value=data.value;
    for(const [key] of keys){const d=new Date(value[key]*1000);form.elements[key].value=value[key]?new Date(d.getTime()-d.getTimezoneOffset()*60000).toISOString().slice(0,16):'';}
    form.elements.contractStoneReduction.value=value.contractStoneReduction;
    form.elements.contractStoneReduction.max=String(data.maximumReduction);
    dialog.querySelector('.arb-note').textContent=data.note+' 当前雾核费用：'+data.stoneCost+'。'+(data.pcRoomFromPremium?'账号现有会员已提供PC房资格。':'');
  }
  button.onclick=async()=>{const c=getTarget();if(!c){window.DNF110GMContext?.toast('请先选择角色。');return;}button.disabled=true;target=c.character_id??c.id;value=null;dialog.querySelector('.arb-owner').textContent=c.name;status.textContent='读取中…';dialog.showModal();try{await load();status.textContent='';}catch(e){status.textContent=e.message;}finally{button.disabled=false;}};
  dialog.querySelector('.arb-close').onclick=()=>dialog.close();
  form.onsubmit=async e=>{e.preventDefault();if(!value)return;const data={...value};for(const [key] of keys)data[key]=form.elements[key].value?Math.floor(new Date(form.elements[key].value).getTime()/1000):0;data.contractStoneReduction=Number(form.elements.contractStoneReduction.value);
    const save=form.querySelector('[type=submit]');save.disabled=true;button.disabled=true;try{const r=await fetch('/api/characters/'+target+'/arbitrator',{method:'POST',headers:{'Content-Type':'application/json','X-GM-Request':'1'},body:JSON.stringify(data)});const out=await r.json();if(!r.ok)throw Error(out.error||'保存失败');await load();status.textContent='已保存，下次入场生效。';}catch(e){status.textContent=e.message;}finally{save.disabled=false;button.disabled=false;}
  };
})();
