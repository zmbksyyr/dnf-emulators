(() => {
 let item=null,offset=0,total=0,sequence=0,type='',opener=null,submitError='',shownFor=null;
 let optionState=null,optionLoad=0;
 const optionPanel=elPanel();
 function elPanel(){const panel=document.createElement('section');panel.id='equipment-custom-options';$('#equipment-upgrades').after(panel);return panel;}
 const chosenOptions=()=>[...optionPanel.querySelectorAll('select')].map(e=>Number(e.value));
 const optionsReady=()=>optionState&&(!optionState.required||(chosenOptions().length===4&&chosenOptions().every((id,i)=>optionState.slots[i].some(o=>o.id===id))&&new Set(chosenOptions()).size===4));
 async function loadOptions(entry){
  const token=++optionLoad;optionState=null;optionPanel.replaceChildren(el('p','正在读取装备词条…','hint'));
  try{const data=await api(`equipment/${entry.id}/custom-options`);if(token!==optionLoad)return;optionState=data;optionPanel.replaceChildren();
   if(data.required){optionPanel.append(el('h3','选择四个自定义词条'),el('p','四个词条不可重复；本批装备使用相同选择。','hint'));
    for(let i=0;i<4;i++){const label=el('label',undefined,'mail-field'),search=el('input'),select=el('select'),detail=el('small');search.type='search';search.placeholder='搜索词条属性或 ID';search.setAttribute('aria-label',`搜索词条 ${i+1}`);select.setAttribute('aria-label',`词条 ${i+1}`);select.required=true;
     const render=()=>{const current=select.value,q=search.value.trim().toLocaleLowerCase();select.replaceChildren();const empty=el('option','请选择词条');empty.value='';select.append(empty);for(const o of data.slots[i]){const desc=String(o.label??o.description??'');if(String(o.id)!==current&&q&&!`${o.id} ${desc}`.toLocaleLowerCase().includes(q))continue;const choice=el('option',`#${o.id} · ${desc.replace(/\s+/g,' ')}`);choice.value=String(o.id);select.append(choice);}select.value=current;};
     search.oninput=render;select.onchange=()=>{const picked=data.slots[i].find(o=>o.id===Number(select.value));detail.textContent=picked?.label??picked?.description??'';window.updateEquipmentControls();};detail.style.whiteSpace='pre-wrap';render();label.append(el('span',`词条 ${i+1}`),search,select,detail);optionPanel.append(label);}
   }
  }catch(e){if(token!==optionLoad)return;optionState=null;optionPanel.replaceChildren(el('p',e.message,'hint'));}
  window.updateEquipmentControls();
 }
 const batches=new Map(),labels=['普通','高级','稀有','神器','史诗','勇者','传说','神话','太初'];
 const groups={'武器与称号':{'weapon':'武器','title name':'称号'},'防具':{coat:'上衣',pants:'下装',shoulder:'肩部',waist:'腰带',shoes:'鞋子'},'首饰与特殊装备':{amulet:'项链',wrist:'手镯',ring:'戒指',support:'辅助装备','magic stone':'魔法石',earring:'耳环'}};
 groups['光环']={'aurora avatar':'光环装扮'};
 groups['宠物与宠物装备']={'creature':'宠物 / 宠物蛋','artifact red':'红色宠物装备','artifact blue':'蓝色宠物装备','artifact green':'绿色宠物装备'};
 const types=Object.assign({},...Object.values(groups));
 const isPet=entry=>entry&&(entry.type==='creature'||entry.type.startsWith('artifact '));
 const jobs=['swordman','fighter','gunner','mage','priest','at gunner','thief','at fighter','at mage','demonic swordman','creator mage','at swordman','knight','demonic lancer','at priest','gun blader','archer','imperial knight'];
 const el=(tag,text,cls)=>{const e=document.createElement(tag);if(text!==undefined)e.textContent=text;if(cls)e.className=cls;return e;};
 function selectCharacterJob(){ $('#item-job').value=jobs[selected?.classId]??''; }
 function bindIcon(img,id){img.classList.remove('loaded');img.onload=()=>img.classList.add('loaded');img.onerror=()=>img.classList.remove('loaded');img.src=`/api/equipment/${id}/icon`;}
 function nav(){const root=$('#item-category-nav');root.replaceChildren();function add(key,label){const b=el('button',label,'cat'+(type===key?' active':''));b.type='button';b.onclick=()=>{type=key;nav();search();};root.append(b);}add('','全部装备');for(const [title,entries] of Object.entries(groups)){root.append(el('div',title,'group-title'));for(const [key,label] of Object.entries(entries))add(key,label);}}
 window.updateEquipmentControls=()=>{
  // 发放装备页不做职业校验：所有物品均可发放给当前角色（搜索时仍按搜索条件过滤）。
  const compatible=!!(item&&selected);
  $('#equipment-upgrade').disabled=busy;$('#equipment-amplify').disabled=busy;$('#equipment-forging').disabled=busy||item?.type!=='weapon';$('#equipment-count').disabled=busy;
  $('#equipment-send').disabled=!onlineMailReady||busy||!compatible||!optionsReady();
  optionPanel.querySelectorAll('select,input').forEach(e=>e.disabled=busy);
  $('#mail-state').textContent=submitError||(!onlineMailReady?'请启动启用GM接口的服务端。':!compatible?'请先选择角色和物品。':!optionsReady()?'请先选择四个不同的有效词条，或等待词条加载完成。':'默认 100% 最上级 · 通过服务端在线发放，打开游戏邮箱即可领取。');
  $('#mail-form .mail-dialog-heading .hint').textContent='通过游戏邮件发放物品';
  $('#mail-form .mail-field small').textContent='每批最多 9 件，每件单独一封邮件。';
 };
 function close(force=false){if(busy&&force!==true)return;$('#mail-overlay').classList.add('hidden');++optionLoad;opener?.focus();}
 function open(entry,button){submitError='';item=entry;loadOptions(entry);opener=button;$('#mail-item-name').textContent=item.name;$('#mail-item-name').className=`rarity-${item.rarity}`;$('#mail-item-meta').textContent=`#${item.id} · ${types[item.type]||item.type} · Lv.${item.level} · 耐久 ${item.durability}`;$('#mail-target').textContent=selected?.name||'请选择角色';bindIcon($('#mail-item-icon-image'),item.id);$('#equipment-count').value=1;$('#equipment-upgrade').value=0;$('#equipment-amplify').value=0;$('#equipment-forging').value=0;const noEnhance=isPet(item)||item.type==='title name'||item.type.endsWith(' avatar')||item.type==='odd'||item.type==='talisman'||item.type==='flag'||item.type==='name tag';$('#equipment-upgrades').hidden=noEnhance;$('#equipment-forging').disabled=item.type!=='weapon';$('#mail-overlay').classList.remove('hidden');window.updateEquipmentControls();$('#equipment-count').focus();}
 async function search(reset=true){if(reset)offset=0;const token=++sequence;const size=Number($('#item-page-size').value);const root=$('#item-results');root.replaceChildren();let row=el('tr');let cell=el('td','正在读取物品…','hint');cell.colSpan=7;row.append(cell);root.append(row);
  try{const rarityVal=$('#item-rarity').value;const data=await api('equipment?'+new URLSearchParams({q:$('#item-query').value,type,offset,limit:size,minLevel:$('#item-min-level').value||0,maxLevel:$('#item-max-level').value||150,rarity:rarityVal==='-1'?'':rarityVal,job:jobs.indexOf($('#item-job').value)}));if(token!==sequence)return;total=data.total;root.replaceChildren();
   for(const entry of data.items){const tr=el('tr');tr.append(el('td',entry.id));const name=el('td',undefined,`rarity-${entry.rarity}`);const wrap=el('span',undefined,'item-name-with-icon');const icon=el('span',undefined,'item-result-icon');icon.dataset.itemId=entry.id;icon.tabIndex=0;icon.setAttribute('aria-label',entry.name+' 详情');icon.append(el('span','物'));const img=el('img');img.alt='';img.loading='lazy';bindIcon(img,entry.id);icon.append(img);wrap.append(icon,el('span',entry.name));name.append(wrap);tr.append(name,el('td',entry.level),el('td',labels[entry.rarity]||entry.rarity),el('td',types[entry.type]||entry.type),el('td','1'));const action=el('td');const b=el('button','发放','mini');b.type='button';b.onclick=()=>open(entry,b);action.append(b);tr.append(action);root.append(tr);}
   if(!data.items.length){const tr=el('tr'),td=el('td','没有找到物品','hint');td.colSpan=7;tr.append(td);root.append(tr);}
   $('#item-total').textContent=`共 ${total.toLocaleString()} 个匹配`;$('#item-page').textContent=`第 ${Math.floor(offset/size)+1} / ${Math.max(1,Math.ceil(total/size))} 页`;$('#item-prev').disabled=offset===0;$('#item-next').disabled=offset+size>=total;
  }catch(e){root.replaceChildren();const tr=el('tr'),td=el('td',e.message,'hint');td.colSpan=7;tr.append(td);root.append(tr);}
 }
 $('#item-search').onsubmit=e=>{e.preventDefault();search();};$('#item-filter-reset').onclick=()=>{$('#item-search').reset();selectCharacterJob();type='';nav();search();};$('#item-prev').onclick=()=>{offset=Math.max(0,offset-Number($('#item-page-size').value));search(false);};$('#item-next').onclick=()=>{offset+=Number($('#item-page-size').value);search(false);};$('#item-page-size').onchange=()=>search();
 $('#mail-close').onclick=close;$('#mail-cancel').onclick=close;$('#mail-overlay').onclick=e=>{if(e.target===$('#mail-overlay'))close();};document.addEventListener('keydown',e=>{if($('#mail-overlay').classList.contains('hidden'))return;if(e.key==='Escape')close();if(e.key==='Tab'){const list=[...$('#mail-form').querySelectorAll('button,input,select')].filter(e=>!e.disabled);if(e.shiftKey&&document.activeElement===list[0]){e.preventDefault();list.at(-1).focus();}else if(!e.shiftKey&&document.activeElement===list.at(-1)){e.preventDefault();list[0].focus();}}});
 // The refresh after a delivery reselects the same character: keep its job filter and page (#2257).
 document.addEventListener('dnf110:character-selected',()=>{if(!busy)close();const same=selected!=null&&selected.id===shownFor;shownFor=selected?.id??null;if(!same)selectCharacterJob();window.updateEquipmentControls();if(!document.querySelector('[data-panel="give"]').hidden)search(!same);});
 document.querySelector('[data-tab="give"]').addEventListener('click',()=>{selectCharacterJob();search();});
 $('#mail-form').onsubmit=async e=>{e.preventDefault();if(busy||!onlineMailReady||!selected||!item||!optionsReady())return;const count=Number($('#equipment-count').value);if(!Number.isInteger(count)||count<1||count>9)return;const recipient={id:selected.id,name:selected.name},itemName=item.name;const character=recipient.id,chosen=item.id,equipment={upgradeLevel:Number($('#equipment-upgrade').value),amplifyType:Number($('#equipment-amplify').value),forgingLevel:Number($('#equipment-forging').value),customOptionIds:optionState.required?chosenOptions():null},key=`${character}:${chosen}:${count}:${JSON.stringify(equipment)}`;if(!batches.has(key))batches.set(key,crypto.randomUUID());submitError='';busy=true;lock();try{const result=await api(`characters/${character}/equipment-mail`,{requestId:batches.get(key),itemId:chosen,count,equipment});batches.delete(key);close(true);await afterMailDelivery(recipient,itemName,count);}catch(e){submitError=e.message;$('#mail-state').textContent=e.message;message(e.message,'error','邮件未发送');}finally{busy=false;lock();}};
 selectCharacterJob();nav();search();
})();
