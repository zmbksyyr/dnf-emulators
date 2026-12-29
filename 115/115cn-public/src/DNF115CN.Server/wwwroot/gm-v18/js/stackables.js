let stackOffset=0,stackTotal=0,stackSequence=0;
let stackType='',stackTypes=[];
function showStackableItem(itemId) {
  if (!Number.isSafeInteger(itemId) || itemId <= 0) return;
  stackType=''; stackOffset=0; $('#stack-query').value=String(itemId);
  [...$('#stack-type-nav').children].forEach((button,index)=>{
    button.classList.toggle('active',index===0); button.setAttribute('aria-pressed',String(index===0));
  });
  document.querySelector('[data-tab="stackables"]').click();
}
async function loadStackTypes(){
  stackTypes=await api('stackable-types');
  const nav=$('#stack-type-nav');nav.replaceChildren();
  for(const entry of [{type:'',label:'全部类型',count:stackTypes.reduce((n,x)=>n+x.count,0)},...stackTypes]){
    const button=document.createElement('button');button.type='button';button.className='cat';button.textContent=`${entry.label} (${entry.count})`;
    button.classList.toggle('active',entry.type===stackType);button.setAttribute('aria-pressed',String(entry.type===stackType));
    button.onclick=()=>{stackType=entry.type;stackOffset=0;for(const b of nav.children){b.classList.toggle('active',b===button);b.setAttribute('aria-pressed',String(b===button));}loadStackables();};nav.append(button);
  }
}
const stackRequests=new Map();
const stackPageSize=()=>{const s=document.getElementById('stack-page-size');return Number(s?s.value:35)||35;};
async function loadStackables(){
  const sequence=++stackSequence;
  try{
    if(!stackTypes.length)await loadStackTypes();
    const size=stackPageSize(),query=$('#stack-query').value.trim();
    const data=await api(`stackables?q=${encodeURIComponent(query)}&type=${encodeURIComponent(stackType)}&offset=${stackOffset}&limit=${size}`);
    if(sequence!==stackSequence)return;
    stackTotal=data.total;$('#stack-results').replaceChildren();
    for(const item of data.items){
      const row=document.createElement('tr'),name=document.createElement('td'),wrap=document.createElement('div');wrap.className='gm-inventory-item';
      const title=document.createElement('span');title.textContent=`${item.name} · #${item.id}`;wrap.append(createItemIcon(item.id,0),title);name.append(wrap);row.append(name);
      const description=(item.description??'').trim();
      if(description){const note=document.createElement('small');note.textContent=description;note.style.display='block';note.style.whiteSpace='pre-wrap';name.append(note);}
      const rawLimit=Number(item.stackLimit);
      const limit=Number.isFinite(rawLimit)&&rawLimit>0?Math.min(1000000,Math.floor(rawLimit)):1000000;
      for(const text of [stackTypes.find(x=>(x.type||'').replace(/[\[\]]/g,'')===item.type)?.label??item.type,limit]){const cell=document.createElement('td');cell.textContent=text;row.append(cell);}
      const quantity=document.createElement('td'),input=document.createElement('input');input.type='number';input.min=1;input.max=limit;input.value=1;input.setAttribute('aria-label',`${item.name} 发放数量`);input.style.width='140px';quantity.append(input);row.append(quantity);
      const action=document.createElement('td'),send=document.createElement('button');send.type='button';send.className='write';send.textContent='发放';
      send.onclick=async()=>{
        if(busy||!onlineMailReady||!selected||!input.reportValidity())return;
        const recipient={id:selected.id,name:selected.name};const id=recipient.id,count=Number(input.value),key=JSON.stringify([id,item.id,count]);
        if(!confirm(`向「${selected.name}」发送 ${item.name} × ${count}？`))return;
        if(!stackRequests.has(key))stackRequests.set(key,crypto.randomUUID());
        busy=true;lock();try{const result=await api(`characters/${id}/stackable-mail`,{requestId:stackRequests.get(key),itemId:item.id,count});stackRequests.delete(key);await afterMailDelivery(recipient,item.name,count);}catch(e){message(e.message,'error');}finally{busy=false;lock();}
      };action.append(send);row.append(action);$('#stack-results').append(row);
    }
    if(!data.items.length){const row=document.createElement('tr'),cell=document.createElement('td');cell.colSpan=5;cell.textContent='没有匹配的通用物品';row.append(cell);$('#stack-results').append(row);}
    const page=Math.floor(stackOffset/size)+1,pages=Math.max(1,Math.ceil(stackTotal/size));
    // #1944: the search box can be scrolled out of view; show the page count and the active keyword.
    $('#stack-page').textContent=`第 ${page} / ${pages} 页 · 共 ${stackTotal} 件`+(query?` · 已按“${query}”筛选，点“重置”查看全部`:'');
    $('#stack-prev').disabled=stackOffset===0;$('#stack-next').disabled=stackOffset+size>=stackTotal;lock();
  }catch(e){message(e.message,'error');}
}
$('#stack-search').onsubmit=e=>{e.preventDefault();stackOffset=0;loadStackables();};
$('#stack-reset').onclick=async()=>{stackType='';stackOffset=0;$('#stack-query').value='';try{await loadStackTypes();await loadStackables();}catch(e){message(e.message,'error');}};
$('#stack-prev').onclick=()=>{stackOffset=Math.max(0,stackOffset-stackPageSize());loadStackables();};
$('#stack-next').onclick=()=>{stackOffset+=stackPageSize();loadStackables();};
$('#stack-page-size').onchange=()=>{stackOffset=0;loadStackables();};
document.querySelector('[data-tab="stackables"]').addEventListener('click',()=>loadStackables());
document.addEventListener('dnf110:character-selected',()=>{if(!document.querySelector('[data-panel="stackables"]').hidden)loadStackables();});
async function loadCubes(){
  if(!selected)return;const id=selected.id;
  $('#cube-cards').replaceChildren();$('#cube-status').textContent='正在读取账号晶体…';
  try{const data=await api(`characters/${id}/cubes`);if(selected?.id!==id)return;
    $('#cube-status').textContent=data.enabled?'数量已从服务端读取。':'此服务端尚未启用晶体同步验证。';
    for(const {itemId,name,count} of data.items){
      const form=document.createElement('form');form.className='side-card';const heading=document.createElement('div');heading.className='gm-inventory-item';const title=document.createElement('strong');title.textContent=name;heading.append(createItemIcon(itemId,0),title);
      const label=document.createElement('label');label.textContent='数量';const input=document.createElement('input');input.type='number';input.min=0;input.max=2147483647;input.required=true;input.value=count;label.append(input);
      const button=document.createElement('button');button.type='submit';button.textContent='保存数量';button.disabled=!data.enabled||busy||!onlineAdminReady;
      form.append(heading,label,button);form.onsubmit=async e=>{e.preventDefault();if(selected?.id!==id||!data.enabled||busy)return;
        if(data.online){message('该账号下有角色在线，无法修改共享晶体仓库。请将账号下全部角色退回选角界面后刷新再修改。','error');return;}
        try{
          const st=await api(`characters/${selected.id}/cubes`);
          if(st && st.online){message('该账号下有角色在线，无法修改共享晶体仓库。请将账号下全部角色退回选角界面后刷新再修改。','error');return;}
        }catch(e){ /* 检测失败不阻塞：后端提交时仍有二次校验与 409 翻译 */ }
        await manage('cube',{expectedItemId:itemId,expectedRevision:data.revision,value:Number(input.value)});await loadCubes();};$('#cube-cards').append(form);
    }
  }catch(e){$('#cube-status').textContent=e.message;}
}
$('#cube-refresh').onclick=loadCubes;
document.querySelector('[data-tab="cubes"]').addEventListener('click',loadCubes);
document.addEventListener('dnf110:character-selected',()=>{if(!document.querySelector('[data-panel="cubes"]').hidden)loadCubes();});
