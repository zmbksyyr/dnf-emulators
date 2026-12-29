const inventoryView = {owner:null, rows:[], sequence:0, loading:false, error:'', group:'all', chosen:null, mode:'grid', deletion:null, selection:new Set(), selectionMode:false, sendInputs:[]};
const inventoryGroups = [['all','全部'],['equipment','装备'],['consumable','消耗品'],['material','材料'],['avatar','时装'],['pet','宠物'],['emblem','徽章'],['worn','已穿戴'],['quest','任务'],['cargo','仓库'],['quick','快捷栏'],['other','其他']];
function inventoryGroup(row) {
  if ([2,12,49].includes(row.listType)) return 'cargo';
  return ({'bag-equipment':'equipment','bag-avatar':'avatar','bag-creature':'pet','worn':'worn','worn-avatar':'worn','worn-creature':'worn',
    'bag-emblem':'emblem','bag-quest':'quest','bag-material':'material','bag-consumable':'consumable','bag-waste':'quick'})[row.category] || 'other';
}
const inventoryKey = row => `${row.listType}:${row.slot}`;
const inventoryLabel = row => inventoryGroups.find(([key]) => key === inventoryGroup(row))[1];
const inventoryName = row => row.display?.name || `物品 #${row.itemId}`;
const inventoryCanDelete = row => [0,1,3,7].includes(row.listType) && row.instance > 0;
function inventoryNode(tag, text, cls) { const node=document.createElement(tag); if(text!==undefined)node.textContent=text; if(cls)node.className=cls; return node; }
function inventoryItems() { return inventoryView.rows.filter(row => !(row.listType === 0 && row.slot < 3)); }
async function loadInventory() {
  const owner=selected?.id; if(owner==null)return;
  const sequence=++inventoryView.sequence;
  if(inventoryView.owner!==owner) {
    inventoryView.owner=owner; inventoryView.group='all'; inventoryView.chosen=null;
    document.getElementById('inventory-query').value='';
    document.getElementById('inventory-delete-dialog').close(); inventoryView.deletion=null;
  }
  hideItemTooltip();
  inventoryView.loading=true; inventoryView.error=''; inventoryView.rows=[]; renderInventory();
  try {
    const data=await api(`characters/${owner}/inventory`);
    if(selected?.id!==owner || sequence!==inventoryView.sequence)return;
    inventoryView.rows=data; inventoryView.loading=false; renderInventory();
    await Promise.allSettled(data.filter(row=>row.itemId>0 && !(row.listType===0&&row.slot<3)).map(async row=> {
      const d=await getItemDisplay(row.itemId);
      // GM 背包行自带 name（如「黄金乡 : 华彩光辉星蕴石」）优先保留；
      // 资源索引查不到的物品（kind=unknown → 返回“物品 #ID”）不覆盖行名。
      row.display={...(d||{}), name:row.display?.name||d?.name, rarity:d?.rarity??row.display?.rarity??0};
    }));
    if(selected?.id===owner && sequence===inventoryView.sequence)renderInventory();
  } catch(error) {
    if(selected?.id===owner && sequence===inventoryView.sequence){inventoryView.error=error.message;inventoryView.loading=false;renderInventory();}
  }
}
function renderInventory() {
  const root=document.getElementById('inventory-grid'), nav=document.getElementById('inventory-groups');
  const activeKey=document.activeElement?.dataset.inventoryKey;
  root.replaceChildren(); nav.replaceChildren();
  const items=inventoryItems(), query=document.getElementById('inventory-query').value.trim().toLowerCase();
  const filtered=items.filter(row=>(inventoryView.group==='all'||inventoryGroup(row)===inventoryView.group)&&`${inventoryName(row)} ${row.itemId}`.toLowerCase().includes(query));
  const selCount=inventoryView.selection.size;
  document.getElementById('inventory-summary').textContent=inventoryView.loading?'正在读取背包…':inventoryView.error?'背包读取失败':`共 ${items.length} 个已占用槽位 · 当前显示 ${filtered.length} 件${selCount?` · 已选 ${selCount} 件`:''}`;
  const wallet=document.getElementById('inventory-wallet'); wallet.replaceChildren();
  for(const row of inventoryView.rows.filter(row=>row.listType===0&&row.slot<3))wallet.append(inventoryNode('span',`${['金币','复活币','胜点'][row.slot]} ${Number(row.count).toLocaleString('zh-CN')}`));
  for(const [key,label] of inventoryGroups) {
    const count=key==='all'?items.length:items.filter(row=>inventoryGroup(row)===key).length;
    if(!count && !['all','equipment','avatar'].includes(key) && inventoryView.group!==key)continue;
    const button=inventoryNode('button',undefined,'inventory-group');button.type='button';button.setAttribute('aria-pressed',String(key===inventoryView.group));
    button.append(inventoryNode('span',label),inventoryNode('small',String(count)));
    button.onclick=()=>{inventoryView.group=key;renderInventory();};nav.append(button);
  }
  root.classList.toggle('is-list',inventoryView.mode==='list');
  document.querySelectorAll('[data-inventory-view]').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.inventoryView===inventoryView.mode)));
  if(inventoryView.loading || inventoryView.error || !filtered.length) {
    const empty=inventoryNode('div',undefined,'inventory-empty');
    empty.append(inventoryNode('strong',inventoryView.loading?'正在读取背包…':inventoryView.error?'暂时无法读取背包':query?'没有匹配的物品':'这个分区暂无物品'));
    empty.append(inventoryNode('p',inventoryView.error|| (inventoryView.loading?'请稍候。':query?'试试物品名称或 ID，也可以清空搜索。':'领取邮件后点击刷新，即可查看最新物品。')));root.append(empty);
  } else for(const row of filtered) {
    const tile=inventoryNode('button',undefined,'inventory-tile');tile.type='button';tile.dataset.inventoryKey=inventoryKey(row);
    const selKey=inventoryKey(row); const isSelected=inventoryView.selection.has(selKey);
    if(isSelected)tile.classList.add('is-selected');
    tile.setAttribute('aria-label',`${inventoryName(row)}，${inventoryLabel(row)}，槽位 ${row.slot}，数量 ${row.count}，ID ${row.itemId}`);
    tile.setAttribute('aria-pressed',String(inventoryView.chosen===inventoryKey(row)));
    const visual=inventoryNode('span',undefined,'inventory-visual'),icon=createItemIcon(row.itemId,row.listType);icon.tabIndex=-1;
    visual.append(icon,inventoryNode('span',`×${row.count}`,'inventory-quantity'));
    if(isSelected)visual.append(inventoryNode('span','✓','inventory-sel-mark'));
    tile.append(inventoryNode('small',`${inventoryLabel(row)} · ${row.slot}`,'inventory-slot'),visual,inventoryNode('span',`${inventoryName(row)} #${row.itemId}`,`inventory-name rarity-${row.display?.rarity??0}`));
    tile.onclick=(e)=>{
      if(inventoryView.selectionMode||e.shiftKey){  // 多选模式或 Shift+点击：切换多选
        if(inventoryView.selection.has(selKey))inventoryView.selection.delete(selKey);
        else inventoryView.selection.add(selKey);
        renderInventory(); return;
      }
      inventoryView.chosen=inventoryKey(row);document.querySelectorAll('[data-inventory-key]').forEach(b=>b.setAttribute('aria-pressed',String(b===tile)));renderInventoryDetail();};
    root.append(tile);
    if(activeKey===inventoryKey(row))tile.focus({preventScroll:true});
  }
  renderInventoryDetail(); updateInventoryControls();
  document.dispatchEvent(new Event('dnf110:inventory-rendered'));
}
function renderInventoryDetail() {
  const root=document.getElementById('inventory-detail');root.replaceChildren();
  const row=inventoryView.rows.find(row=>inventoryKey(row)===inventoryView.chosen);
  if(!row || inventoryView.loading || inventoryView.error) {
    root.append(inventoryNode('span','物品详情','inventory-detail-kicker'),inventoryNode('strong','选择一件物品'),inventoryNode('p','点击格子查看物品名称、数量与槽位。','hint'));return;
  }
  root.append(inventoryNode('span',inventoryLabel(row),'inventory-detail-kicker'),createItemIcon(row.itemId,row.listType),inventoryNode('h3',`${inventoryName(row)} #${row.itemId}`,`rarity-${row.display?.rarity??0}`));
  const facts=inventoryNode('dl');
  for(const [label,value] of [['物品 ID',row.itemId],['位置',`${inventoryLabel(row)} · 槽位 ${row.slot}`],['数量',row.count],['耐久',row.durability]])facts.append(inventoryNode('dt',label),inventoryNode('dd',String(value)));
  root.append(facts);
  const copy=inventoryNode('button','复制物品 ID','secondary');copy.type='button';copy.onclick=async()=>{try{await navigator.clipboard.writeText(String(row.itemId));message(`已复制物品 ID：${row.itemId}`);}catch{message(`无法自动复制，请手动复制：${row.itemId}`,'warning');}};root.append(copy);
  if(inventoryCanDelete(row)) {
    const remove=inventoryNode('button','删除整格物品','inventory-remove');remove.type='button';remove.dataset.inventoryDelete='1';remove.onclick=()=>{
      if(busy||!onlineAdminReady||inventoryView.owner!==selected?.id)return;
      inventoryView.deletion={owner:selected.id,row:{...row}};
      document.getElementById('inventory-delete-description').textContent=`将从「${selected.name}」的${inventoryLabel(row)}删除 ${inventoryName(row)} #${row.itemId} × ${row.count}（槽位 ${row.slot}）。此操作删除整格物品。`;
      document.getElementById('inventory-delete-dialog').returnValue='';document.getElementById('inventory-delete-dialog').showModal();
    };root.append(remove);
  }
  if(inventoryIsEquipment(row)) {
    const edit=inventoryNode('button','修改属性','secondary');edit.type='button';edit.dataset.inventoryEdit='1';
    edit.onclick=()=>{if(busy||!onlineAdminReady||inventoryView.owner!==selected?.id)return;openEquipmentAttr({...row});};
    root.append(edit);
  }
  if(!inventoryCanDelete(row) && !inventoryIsEquipment(row)) root.append(inventoryNode('p','此分区当前仅支持查看。','hint'));
  updateInventoryControls();
  const selCount=inventoryView.selection.size;
  if(selCount) {
    const bar=inventoryNode('p',`已选中 ${selCount} 件物品，点击「批量发送」确认发送（再次点击格子可取消选择）。`,'hint');bar.className='inventory-sel-bar';
    root.prepend(bar);
  } else if(inventoryView.selection.size===0 && inventoryView.chosen) {
    root.prepend(inventoryNode('p',inventoryView.selectionMode?'多选模式：点击物品格子勾选，勾选后点击「批量发送」确认发送。':'点击「批量发送」进入多选模式，点击格子勾选后再次点击确认发送。','hint'));
  }
}
function inventoryIsEquipment(row) {
  const pet = inventoryIsPet(row);
  return ((row.category==='bag-equipment'||row.category==='worn'||pet) && row.itemId>0);
}
function inventoryIsPet(row){
  return (typeof row.category==='string' && row.category.includes('creature')) || (Number(row.listType)===3 && Number(row.slot)===26);
}
const inventoryAttr={owner:null,row:null,optionState:null,optionLoad:0};
async function openEquipmentAttr(row) {
  // ★ 2026-10-20：点击"修改属性"时先检测角色在线：在线则阻止并提示，不打开对话框
  if (selected?.id) {
    try {
      const st = await api(`characters/${selected.id}/online-state`);
      if (st && st.online) {
        message('该角色在线，无法修改装备属性。请将当前角色退出到选择角色界面后刷新背包再修改。', 'error');
        return;
      }
    } catch (e) { /* 检测失败不阻塞：后端提交时仍有二次校验 */ }
  }
  inventoryAttr.owner=selected?.id; inventoryAttr.row=row; inventoryAttr.optionState=null;
  const isPet = inventoryIsPet(row);   // ★ 宠物仅开放附魔
  let isTitle = false;   // ★ 称号仅开放附魔（与宠物一致）
  try {
    const disp = (row.display && row.display.type) ? row.display : await getItemDisplay(row.itemId);
    isTitle = String(disp?.type || '').trim().replace(/[[\]]/g, '') === 'title name';
  } catch (e) { /* 判断失败按普通装备处理 */ }
  inventoryAttr.isTitle = isTitle;
  const enchantOnly = isPet || isTitle;
  const dlg=document.getElementById('equipment-attr-dialog');
  const curUpgrade = Number(row.upgradeLevel ?? row.reinforce ?? 0) || 0;
  const curAmplify = Number(row.amplifyType ?? row.amplifyAttr ?? 0) || 0;
  const curForging = Number(row.forgingLevel ?? 0) || 0;
  const curEnchantId = Number(row.enchantCardId ?? 0) || 0;
  const curEnchantTier = Number(row.enchantTier ?? 0) || 0;
  const curEnchantLabel = curEnchantId > 0 ? `${row.enchantCardName || ('卡片 #' + curEnchantId)}（阶位 ${curEnchantTier}）` : '无附魔';
  document.getElementById('equipment-attr-desc').textContent=`正在修改「${selected?.name||''}」的${inventoryLabel(row)}：${inventoryName(row)} #${row.itemId}（槽位 ${row.slot}）。修改后角色重上即可生效。`;
  document.getElementById('equipment-attr-upgrade').value=curUpgrade;
  document.getElementById('equipment-attr-amplify').value=curAmplify;
  document.getElementById('equipment-attr-forging').value=curForging;
  for (const id of ['equipment-attr-upgrade','equipment-attr-amplify','equipment-attr-forging']) {
    const wrap=document.getElementById(id).closest('.mail-field'); if(wrap) wrap.hidden=enchantOnly;
  }
  document.getElementById('equipment-attr-options').hidden=enchantOnly;
  dlg.querySelector('h3').textContent=isPet?'修改宠物属性（仅附魔）':(isTitle?'修改称号属性（仅附魔）':'修改装备属性');
  const enchSel=document.getElementById('equipment-attr-enchant');
  enchSel.replaceChildren();
  const keepOpt=inventoryNode('option','保持现状（默认）'); keepOpt.value='keep'; enchSel.append(keepOpt);
  const clearOpt=inventoryNode('option','清除附魔'); clearOpt.value='clear'; enchSel.append(clearOpt);
  enchSel.value='keep';
  const tierSelInit=document.getElementById('equipment-attr-enchant-tier');
  tierSelInit.disabled=true;
  const hint=document.getElementById('equipment-attr-enchant-hint'); hint.hidden=true; hint.textContent='';
  const descBox=document.getElementById('equipment-attr-enchant-desc'); descBox.hidden=false; descBox.textContent=`保持现状：不修改该装备的附魔（当前：${curEnchantLabel}）。`;
  const applyEnchantSelect=()=>{
    const cur=enchSel.options[enchSel.selectedIndex]||null;
    const v=cur?cur.value:'keep';
    const tierSel=document.getElementById('equipment-attr-enchant-tier');
    const hint2=document.getElementById('equipment-attr-enchant-hint');
    if(v==='keep'||v==='clear'){
      tierSel.replaceChildren();
      const o=inventoryNode('option','0 档'); o.value='0'; tierSel.append(o);
      tierSel.disabled=true;
      descBox.hidden=false;
      descBox.textContent=v==='keep'?`保持现状：不修改该装备的附魔（当前：${curEnchantLabel}）。`:'清除附魔：移除该装备当前的附魔效果。';
      return;
    }
    if(!inventoryAttr.enchantCards){ return; }
    const d=inventoryAttr.enchantCards;
    if(d.error){hint2.textContent=d.error;hint2.hidden=false;return;}
    if(!d.part||!d.cards.length){hint2.textContent=d.hint||'该装备不支持部位附魔选择。';hint2.hidden=false;return;}
    hint2.textContent=`当前装备部位：${d.part}。${d.hint||''}`;hint2.hidden=false;
    const cur2=cur;
    let td=null; try{ td=JSON.parse(cur2.dataset.tierDescs||'') }catch(e){ td=null }
    if(td && Object.keys(td).length){
      tierSel.disabled=false;
      tierSel.replaceChildren();
      const keys=Object.keys(td).map(Number).sort((a,b)=>a-b);
      for(const k of keys){
        const o=inventoryNode('option', k===0?'0 档（未升级）':k===1?'1 档（升级 1 次）':k===2?'2 档（满级）':`${k} 档`);
        o.value=String(k); tierSel.append(o);
      }
      const def=String(cur2.dataset.tier);
      tierSel.value = td[def]!==undefined ? def : String(keys[keys.length-1]);
      const show=()=>{
        const d2=td[tierSel.value];
        if(d2){descBox.textContent=cur2.dataset.name+'\n'+d2;descBox.hidden=false;}
        else{descBox.hidden=true;descBox.textContent='';}
      };
      tierSel.onchange=show;
      show();
    } else {
      tierSel.disabled=true;
      tierSel.replaceChildren();
      const o=inventoryNode('option', String(cur2.dataset.tier)==='0'?'0 档（固定）':`${cur2.dataset.tier} 档`);
      o.value=String(cur2.dataset.tier); tierSel.append(o);
      tierSel.value=String(cur2.dataset.tier);
      tierSel.onchange=null;
      if(cur2.value!=='0'&&cur2.dataset.desc){descBox.textContent=cur2.dataset.name+'\n'+cur2.dataset.desc;descBox.hidden=false;}
      else{descBox.hidden=true;descBox.textContent='';}
    }
  };
  window.__inventoryOpenEnchantApply=applyEnchantSelect;
  enchSel.onchange=applyEnchantSelect;
  const token=++inventoryAttr.optionLoad;
  (async()=>{
    try {
      const d=await api(`enchant/cards?itemId=${row.itemId}`);
      if(token!==inventoryAttr.optionLoad)return;
      inventoryAttr.enchantCards=d;
      if(!d.error && d.part && d.cards.length){
        for(const c of d.cards){
          const o=inventoryNode('option',`${c.name}${c.group==='aux'?'（备选）':''}`);
          o.value=String(c.cardId); o.dataset.tier=c.tier; o.dataset.desc=c.desc||''; o.dataset.name=c.name||'';
          o.dataset.tierDescs=JSON.stringify(c.tierDescs||{});
          enchSel.append(o);
        }
        enchSel.value='keep';
        descBox.hidden=false; descBox.textContent=`保持现状：不修改该装备的附魔（当前：${curEnchantLabel}）。`;
      } else if(!d.error){
        hint.textContent=d.hint||'该装备不支持部位附魔选择。';hint.hidden=false;
      }
    } catch(e){ if(token===inventoryAttr.optionLoad){hint.textContent=`附魔列表读取失败：${e.message}`;hint.hidden=false;} }
  })();
  const box=document.getElementById('equipment-attr-options'); box.replaceChildren();
  box.append(inventoryNode('p','正在读取词条信息…','hint'));
  try {
    const data=await api(`equipment/${row.itemId}/custom-options`);
    if(token!==inventoryAttr.optionLoad)return;
    inventoryAttr.optionState=data; box.replaceChildren();
    if(data && data.required && Array.isArray(data.slots)) {
      const savedOpts = Array.isArray(row.customOptionIds) ? row.customOptionIds : [];
      box.append(inventoryNode('h4','选择四个自定义词条'),inventoryNode('p','四个词条不可重复；仅部分装备支持。','hint'));
      for(let i=0;i<4;i++) {
        const wrap=document.createElement('label'); wrap.className='mail-field';
        const span=inventoryNode('span',`词条 ${i+1}`), sel=document.createElement('select');
        sel.setAttribute('aria-label',`自定义词条 ${i+1}`);
        const empty=inventoryNode('option','请选择词条'); empty.value='';
        sel.append(empty);
        for(const o of (data.slots[i]||[])) {
          const opt=inventoryNode('option',`#${o.id} · ${(o.label||o.description||'').replace(/\s+/g,' ')}`); opt.value=String(o.id);
          sel.append(opt);
        }
        if(savedOpts[i]) sel.value=String(savedOpts[i]);
        wrap.append(span,sel); box.append(wrap);
      }
    } else {
      box.append(inventoryNode('p','该装备不支持自定义词条，仅可修改强化 / 增幅 / 锻造。','hint'));
    }
  } catch(e) {
    if(token!==inventoryAttr.optionLoad)return;
    box.replaceChildren(); box.append(inventoryNode('p',`词条信息读取失败：${e.message}（仍可修改强化 / 增幅 / 锻造）`,'hint'));
  }
  dlg.returnValue=''; dlg.showModal();
}
function updateInventoryControls() {
  document.getElementById('inventory-refresh').disabled=busy||inventoryView.loading;
  document.querySelectorAll('[data-inventory-delete]').forEach(b=>b.disabled=busy||!onlineAdminReady||inventoryView.loading||Boolean(inventoryView.error)||inventoryView.owner!==selected?.id);
  document.querySelectorAll('[data-inventory-edit]').forEach(b=>b.disabled=busy||!onlineAdminReady||inventoryView.loading||Boolean(inventoryView.error)||inventoryView.owner!==selected?.id);
  const send=document.getElementById('inventory-send'); if(send){send.disabled=busy||!onlineAdminReady||inventoryView.loading||Boolean(inventoryView.error)||inventoryView.owner!==selected?.id;send.classList.toggle('selection-mode',inventoryView.selectionMode);}
}
document.getElementById('inventory-query').oninput=renderInventory;
document.getElementById('inventory-clear').onclick=()=>{document.getElementById('inventory-query').value='';renderInventory();};
document.getElementById('inventory-refresh').onclick=loadInventory;
document.getElementById('inventory-send').onclick=()=>{
  if(busy||!onlineAdminReady||inventoryView.owner!==selected?.id)return;
  if(!selected?.id){message('请先选择当前角色。','warning');return;}
  if(!inventoryView.selection.size){
    // 无选中：点击一次切换多选模式
    inventoryView.selectionMode=!inventoryView.selectionMode;
    if(inventoryView.selectionMode)message('已进入多选模式：点击物品格子即可勾选，勾选后再次点击「批量发送」确认发送。');
    else message('已退出多选模式。');
    updateInventoryControls(); renderInventory();
    return;
  }
  const target=document.getElementById('inventory-send-target');
  target.replaceChildren();
  const groups=new Map();
  for(const c of (typeof rows!=='undefined' ? rows : [])){if(!groups.has(c.accountId))groups.set(c.accountId,[]);groups.get(c.accountId).push(c);}
  const sorted=[...groups.keys()].sort((a,b)=>a-b);
  for(const acct of sorted){
    const cs=groups.get(acct);
    const og=document.createElement('optgroup');
    og.label=`账号 ${acct} (${cs[0].accountName??acct})`;
    for(const c of cs){
      const o=document.createElement('option');
      o.value=c.id; o.textContent=`${c.name} · Lv.${c.level}`;
      if(String(c.id)===String(selected.id))o.disabled=true;
      og.append(o);
    }
    target.append(og);
  }
  const box=document.getElementById('inventory-send-items');
  box.replaceChildren(); inventoryView.sendInputs=[];
  for(const row of inventoryView.rows.filter(r=>inventoryView.selection.has(inventoryKey(r)))){
    const line=document.createElement('label'); line.className='inventory-send-line';
    line.append(inventoryNode('span',`${inventoryName(row)} #${row.itemId} · ${inventoryLabel(row)} 槽 ${row.slot}`));
    const input=document.createElement('input'); input.type='number'; input.min=1; input.step=1;
    const equipLike=inventoryIsEquipment(row);
    input.value=equipLike?'1':String(row.count); input.disabled=equipLike;
    if(equipLike)line.append(inventoryNode('span','×1（固定）','hint'));
    inventoryView.sendInputs.push({key:inventoryKey(row),input});
    line.append(input); box.append(line);
  }
  document.getElementById('inventory-send-dialog').returnValue='';
  document.getElementById('inventory-send-dialog').showModal();
};
document.getElementById('inventory-send-dialog').addEventListener('close',async()=>{
  if(document.getElementById('inventory-send-dialog').returnValue!=='confirm')return;
  const targetVal=document.getElementById('inventory-send-target').value;
  if(!targetVal){message('请选择目标角色。','warning');return;}
  const rows2=inventoryView.rows.filter(r=>inventoryView.selection.has(inventoryKey(r)));
  const items=rows2.map((row,i)=>{
    const rec=inventoryView.sendInputs[i]; const input=rec&&rec.key===inventoryKey(row)?rec.input:null;
    const count=input&&!input.disabled?(Math.max(1,Number(input.value)||1)):1;
    return {instance:row.instance,itemId:row.itemId,listType:row.listType,slot:row.slot,count};
  });
  if(!items.length){message('没有可发送的物品。','warning');return;}
  try{
    const result=await api('inventory/send-multi',{sourceCharacterId:selected.id,targetCharacterId:Number(targetVal),items});
    message(result.message||'发送完成。');
    inventoryView.selection.clear(); inventoryView.selectionMode=false; updateInventoryControls(); renderInventory();
  }catch(e){message(e.message,'error');}
});
document.querySelectorAll('[data-inventory-view]').forEach(b=>b.onclick=()=>{inventoryView.mode=b.dataset.inventoryView;renderInventory();});
document.getElementById('inventory-delete-dialog').addEventListener('close',async()=>{
  const deletion=inventoryView.deletion;inventoryView.deletion=null;
  if(document.getElementById('inventory-delete-dialog').returnValue!=='confirm'||!deletion||selected?.id!==deletion.owner)return;
  const row=deletion.row;
  await manage('delete-item',{listType:row.listType,slot:row.slot,expectedItemId:row.itemId,expectedRevision:row.revision});
});
document.getElementById('equipment-attr-dialog').addEventListener('close',async()=>{
  const ctx=inventoryAttr; const row=ctx.row; inventoryAttr.row=null;
  if(document.getElementById('equipment-attr-dialog').returnValue!=='confirm'||!row||selected?.id!==ctx.owner)return;
  const isPet = inventoryIsPet(row);   // ★ 宠物仅提交附魔
  const enchantOnly = isPet || Boolean(ctx.isTitle);   // ★ 称号仅提交附魔（与宠物一致）
  const attributes={};
  if(!enchantOnly) {
    attributes.upgradeLevel=Number(document.getElementById('equipment-attr-upgrade').value)||0;
    attributes.amplifyAttr=Number(document.getElementById('equipment-attr-amplify').value)||0;
    attributes.forgingLevel=Number(document.getElementById('equipment-attr-forging').value)||0;
  }
  const enchV=document.getElementById('equipment-attr-enchant').value;
  if(enchV==='clear'){ attributes.enchantCardId=0; attributes.enchantTier=0; }
  else if(enchV!=='keep' && enchV!=='0'){ attributes.enchantCardId=Number(enchV); attributes.enchantTier=Number(document.getElementById('equipment-attr-enchant-tier').value)||0; }
  if(!enchantOnly) {
    const selects=[...document.querySelectorAll('#equipment-attr-options select')];
    if(ctx.optionState?.required && selects.length===4 && selects.every(s=>s.value)) {
      attributes.customOptionIds=selects.map(s=>Number(s.value));
    }
  }
  try {
    const result=await api(`characters/${selected.id}/update-equipment`,
      {instance:row.instance,listType:row.listType,slot:row.slot,expectedItemId:row.itemId,attributes});
    message(result.message||'装备属性已修改。');
    await loadInventory();
  } catch(e){ message(e.message,'error'); }
});
