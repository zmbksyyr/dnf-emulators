(()=>{
 const panel=document.querySelector('[data-panel="quests"]'),find=id=>panel.querySelector('#qm-'+id);
 let snapshot=null,owner=null,epoch=0,page=0,chosen=new Set(),sending=false,retryRequest=null;
 const requests=new Map();
 const states={active:'进行中',ready:'可交付',completed:'已完成',available:'未接取'};
 const grades={epic:'主线',achievement:'成就',normal:'普通',daily:'每日',repeat:'重复',mission:'使命',
  'adventure guide':'冒险引导','arad odyssey':'阿拉德冒险','automission':'自动使命','common unique':'一次性普通任务',
  'daily mission':'每日使命','dungeon and life':'地下城与生活','dungeon and life normal':'地下城与生活普通任务',
  episode:'剧情',guide:'引导',hidden:'隐藏',invisible:'不可见',lvacc:'升级加速','normaly repeat':'普通重复',
  proof:'资格证明',side:'支线',special:'特殊','special daily':'特殊每日',title:'称号',urgent:'紧急',wedding:'婚礼'};
 function cell(row,text){const td=document.createElement('td');td.textContent=text;row.append(td);return td;}
 function filtered(){const query=find('search').value.trim().toLowerCase(),status=find('status').value,grade=find('grade').value;
  return (snapshot?.quests||[]).filter(q=>(!status||(status==='ongoing'?['active','ready'].includes(q.status):q.status===status))&&(!grade||q.grade===grade)&&(!query||String(q.questId).includes(query)||(q.name||'').toLowerCase().includes(query)));}
 function render(){
  const list=filtered();page=Math.min(page,Math.max(0,Math.ceil(list.length/30)-1));const body=find('rows');body.replaceChildren();
  for(const q of list.slice(page*30,page*30+30)){
   const tr=document.createElement('tr'),check=document.createElement('input');check.type='checkbox';check.checked=chosen.has(q.questId);check.disabled=sending;
   check.onchange=()=>{check.checked?chosen.add(q.questId):chosen.delete(q.questId);render();};cell(tr,'').append(check);
   const title=cell(tr,'');const name=document.createElement('strong');name.textContent=q.name||`任务 #${q.questId}`;title.append(name);const meta=document.createElement('small');meta.textContent=`#${q.questId} · Lv.${q.level} · ${grades[q.grade]||q.grade||'其他'}`;title.append(meta);
   cell(tr,states[q.status]);cell(tr,q.status==='active'?q.trigger:'—');
   const details=document.createElement('details'),summary=document.createElement('summary');summary.textContent='查看详情';details.append(summary);
   const text=document.createElement('p');text.textContent=q.description||'客户端未提供说明';details.append(text);
   const pre=document.createElement('p');pre.textContent='前置任务：'+(q.prerequisites.map(id=>`${snapshot.quests.find(x=>x.questId===id)?.name||'任务'} #${id}`).join('、')||'无');details.append(pre);cell(tr,'').append(details);
   const actions=cell(tr,'');for(const [action,label,enabled] of [['ready','标记可交',['active','ready'].includes(q.status)],['give-up','放弃',['active','ready'].includes(q.status)],['complete','完成（无奖励）',q.status!=='completed'],['complete-chain','连前置完成',q.status!=='completed'],['uncomplete','取消完成',q.status==='completed']]){
    if(!enabled)continue;const b=document.createElement('button');b.type='button';b.className='secondary mini';b.textContent=label;b.disabled=!snapshot.canEdit||sending;b.onclick=()=>mutate(action,[q.questId]);actions.append(b);
   }body.append(tr);
  }
  if(!list.length){const tr=document.createElement('tr');const td=cell(tr,'没有匹配的任务');td.colSpan=6;body.append(tr);}
  find('count').textContent=`${list.length} 项 · 第 ${page+1} / ${Math.max(1,Math.ceil(list.length/30))} 页 · 已选 ${chosen.size} 项`;
  find('prev').disabled=page===0;find('next').disabled=(page+1)*30>=list.length;
  for(const b of panel.querySelectorAll('[data-batch]'))b.disabled=!snapshot?.canEdit||!chosen.size||sending;
  find('hint').textContent=snapshot?.canEdit?'任务修改已可用。强制完成不发奖励；标记可交后进游戏正常交付。':'当前角色在线。请返回选择角色页面后刷新，再修改任务。';
 }
 async function load(){if(!selected)return;const token=++epoch;owner=selected.id;snapshot=null;chosen.clear();find('rows').replaceChildren();find('message').textContent='正在读取任务…';
  try{const data=await api(`characters/${owner}/quests`);if(token!==epoch||owner!==selected?.id)return;snapshot=data;chosen.clear();
   const previous=find('grade').value;find('grade').replaceChildren(new Option('全部类型',''));
   for(const grade of [...new Set(data.quests.map(q=>q.grade))].filter(Boolean).sort())find('grade').append(new Option(grades[grade]||grade,grade));
   find('grade').value=[...find('grade').options].some(o=>o.value===previous)?previous:'';
   find('message').textContent='';render();}catch(e){if(token===epoch){snapshot=null;find('rows').replaceChildren();find('message').textContent=e.message;}}
 }
 async function mutate(action,ids,retry=false){
  if(sending||owner!==selected?.id||!snapshot?.canEdit)return;
  if(!retry&&!confirm(`对 ${ids.length} 项任务执行${({ready:'标记可交','give-up':'放弃',complete:'无奖励完成','complete-chain':'完成任务及全部前置（无奖励）',uncomplete:'取消完成（不回收奖励）'})[action]}？`))return;
  const target=owner,token=epoch;
  const key=JSON.stringify([target,action,[...ids].sort((a,b)=>a-b)]);
  if(!requests.has(key))requests.set(key,{requestId:crypto.randomUUID(),action,questIds:[...ids],revision:snapshot.revision});
  const request=retry?retryRequest:requests.get(key);retryRequest=request;sending=true;render();find('retry').hidden=true;
  try{const result=await api(`characters/${target}/quests`,request);requests.delete(key);retryRequest=null;await refresh();if(target===selected?.id){await load();find('message').textContent=result.message;}}
  catch(e){const rejected=e.confirmed&&e.httpStatus<500&&e.httpStatus!==408;if(rejected){requests.delete(key);retryRequest=null;}if(token===epoch){find('message').textContent=e.message;find('retry').hidden=rejected;}}
  finally{sending=false;if(snapshot)render();}
 }
 find('refresh').onclick=load;
 find('retry').onclick=()=>{if(retryRequest)mutate(retryRequest.action,retryRequest.questIds,true);};
 for(const id of ['search','status','grade'])find(id).oninput=()=>{page=0;if(snapshot)render();};
 find('prev').onclick=()=>{page--;render();};find('next').onclick=()=>{page++;render();};
 find('select-page').onclick=()=>{for(const q of filtered().slice(page*30,page*30+30))chosen.add(q.questId);render();};
 find('clear').onclick=()=>{chosen.clear();render();};
 for(const b of panel.querySelectorAll('[data-batch]'))b.onclick=()=>mutate(b.dataset.batch,[...chosen]);
 document.querySelector('[data-tab="quests"]').addEventListener('click',load);
 document.addEventListener('dnf110:character-selected',()=>{epoch++;snapshot=null;chosen.clear();retryRequest=null;find('retry').hidden=true;find('rows').replaceChildren();if(!panel.hidden)load();});
})();
