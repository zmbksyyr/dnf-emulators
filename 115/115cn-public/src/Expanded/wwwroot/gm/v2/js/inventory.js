const inventoryView = {owner:null, rows:[], sequence:0, loading:false, error:'', group:'all', chosen:null, mode:'grid', deletion:null};
const inventoryGroups = [['all','全部'],['equipment','装备'],['consumable','消耗品'],['material','材料'],['avatar','时装'],['pet','宠物'],['emblem','徽章'],['worn','已穿戴'],['quest','任务'],['cargo','仓库'],['quick','快捷栏'],['other','其他']];
function inventoryGroup(row) {
  if ([2,12,49].includes(row.listType)) return 'cargo';
  return ({'bag-equipment':'equipment','bag-avatar':'avatar','bag-creature':'pet','worn':'worn','worn-avatar':'worn','worn-creature':'worn',
    'bag-emblem':'emblem','bag-quest':'quest','bag-material':'material','bag-consumable':'consumable','bag-waste':'quick'})[row.category] || 'other';
}
const inventoryKey = row => `${row.listType}:${row.slot}`;
const inventoryLabel = row => inventoryGroups.find(([key]) => key === inventoryGroup(row))[1];
const inventoryName = row => row.display?.name || `物品 #${row.itemId}`;
const inventoryCanDelete = row => [0,1,7].includes(row.listType) && row.instance > 0;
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
    await Promise.allSettled(data.filter(row=>row.itemId>0 && !(row.listType===0&&row.slot<3)).map(async row=> {row.display=await getItemDisplay(row.itemId);}));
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
  document.getElementById('inventory-summary').textContent=inventoryView.loading?'正在读取背包…':inventoryView.error?'背包读取失败':`共 ${items.length} 个已占用槽位 · 当前显示 ${filtered.length} 件`;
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
    const tile=inventoryNode('button',undefined,'inventory-tile');tile.type='button';tile.dataset.inventoryKey=inventoryKey(row);tile.dataset.itemId=row.itemId;
    tile.setAttribute('aria-label',`${inventoryName(row)}，${inventoryLabel(row)}，槽位 ${row.slot}，数量 ${row.count}`);
    tile.setAttribute('aria-pressed',String(inventoryView.chosen===inventoryKey(row)));
    const visual=inventoryNode('span',undefined,'inventory-visual'),icon=createItemIcon(row.itemId,row.listType);icon.tabIndex=-1;
    visual.append(icon,inventoryNode('span',`×${row.count}`,'inventory-quantity'));
    tile.append(inventoryNode('small',`${inventoryLabel(row)} · ${row.slot}`,'inventory-slot'),visual,inventoryNode('span',inventoryName(row),`inventory-name rarity-${row.display?.rarity??0}`));
    tile.onclick=()=>{inventoryView.chosen=inventoryKey(row);document.querySelectorAll('[data-inventory-key]').forEach(b=>b.setAttribute('aria-pressed',String(b===tile)));renderInventoryDetail();};root.append(tile);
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
  root.append(inventoryNode('span',inventoryLabel(row),'inventory-detail-kicker'),createItemIcon(row.itemId,row.listType),inventoryNode('h3',inventoryName(row),`rarity-${row.display?.rarity??0}`));
  const facts=inventoryNode('dl');
  for(const [label,value] of [['物品 ID',row.itemId],['位置',`${inventoryLabel(row)} · 槽位 ${row.slot}`],['数量',row.count],['耐久',row.durability]])facts.append(inventoryNode('dt',label),inventoryNode('dd',String(value)));
  root.append(facts);
  const copy=inventoryNode('button','复制物品 ID','secondary');copy.type='button';copy.onclick=async()=>{try{await navigator.clipboard.writeText(String(row.itemId));message(`已复制物品 ID：${row.itemId}`);}catch{message(`无法自动复制，请手动复制：${row.itemId}`,'warning');}};root.append(copy);
  if(inventoryCanDelete(row)) {
    const remove=inventoryNode('button','删除整格物品','inventory-remove');remove.type='button';remove.dataset.inventoryDelete='1';remove.onclick=()=>{
      if(busy||!onlineAdminReady||inventoryView.owner!==selected?.id)return;
      inventoryView.deletion={owner:selected.id,row:{...row}};
      document.getElementById('inventory-delete-description').textContent=`将从「${selected.name}」的${inventoryLabel(row)}删除 ${inventoryName(row)} × ${row.count}（槽位 ${row.slot}）。此操作删除整格物品。`;
      document.getElementById('inventory-delete-dialog').returnValue='';document.getElementById('inventory-delete-dialog').showModal();
    };root.append(remove);
  } else root.append(inventoryNode('p',row.listType===3?'已穿戴的物品请先在游戏中脱下。':'此分区当前仅支持查看。','hint'));
  updateInventoryControls();
}
function updateInventoryControls() {
  document.getElementById('inventory-refresh').disabled=busy||inventoryView.loading;
  document.querySelectorAll('[data-inventory-delete]').forEach(b=>b.disabled=busy||!onlineAdminReady||inventoryView.loading||Boolean(inventoryView.error)||inventoryView.owner!==selected?.id);
}
document.getElementById('inventory-query').oninput=renderInventory;
document.getElementById('inventory-clear').onclick=()=>{document.getElementById('inventory-query').value='';renderInventory();};
document.getElementById('inventory-refresh').onclick=loadInventory;
document.querySelectorAll('[data-inventory-view]').forEach(b=>b.onclick=()=>{inventoryView.mode=b.dataset.inventoryView;renderInventory();});
document.getElementById('inventory-delete-dialog').addEventListener('close',async()=>{
  const deletion=inventoryView.deletion;inventoryView.deletion=null;
  if(document.getElementById('inventory-delete-dialog').returnValue!=='confirm'||!deletion||selected?.id!==deletion.owner)return;
  const row=deletion.row;
  await manage('delete-item',{listType:row.listType,slot:row.slot,expectedItemId:row.itemId,expectedRevision:row.revision});
});
