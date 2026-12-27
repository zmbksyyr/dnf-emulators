const itemResourceCache = new Map();
const resourceQueue = []; let resourceActive = 0;
function queueItemResource(work) {
  return new Promise((resolve,reject)=>{resourceQueue.push({work,resolve,reject});drainItemResources();});
}
function drainItemResources() {
  while(resourceActive<6 && resourceQueue.length) {
    const {work,resolve,reject}=resourceQueue.shift();resourceActive++;
    Promise.resolve().then(work).then(resolve,reject).finally(()=>{resourceActive--;drainItemResources();});
  }
}
async function getItemDisplay(id) {
  if(Number(id)===0)return {name:'金币',rarity:0};
  const resource=await getItemResource(id),raw=resource.detail;
  if(!raw)return {name:`物品 #${id}`,rarity:0};
  return raw.item ? {
    ...raw.item,
    fields: raw.fields,
    type: raw.equipment_type || raw.item.type,
    ...(resource.kind === 'equipment' ? {} : {description: raw.explain || raw.description || '', level: raw.minimum_level})
  } : raw;
}
function getItemResource(id) {
  const key = String(id);
  if (!itemResourceCache.has(key)) itemResourceCache.set(key, queueItemResource(()=>fetch(`/api/resources/${encodeURIComponent(key)}`).then(async response => {
    if (!response.ok) throw new Error('物品资源查询失败');
    return response.json();
  })).catch(error => { itemResourceCache.delete(key); throw error; }));
  return itemResourceCache.get(key);
}
// Display-only lookup: inventory spaces do not identify the item's resource type.
function createItemIcon(itemId, listType) {
  const root = document.createElement('span');
  root.className = 'gm-item-icon';
  root.dataset.itemId=itemId;
  root.tabIndex=0;
  const fallback = document.createElement('span');
  fallback.textContent = itemId === 0 ? '金' : '物';
  root.append(fallback);
  if (itemId <= 0) return root;
  const image = document.createElement('img');
  image.alt = ''; image.decoding = 'async';
  image.onload = () => {root.classList.add('loaded');};
  image.onerror = () => {image.remove(); root.title = `物品 ${itemId} 暂无可用图标`;};
  getItemResource(itemId).then(resource => {
    if(resource.kind === 'unknown') {root.title = `物品 ${itemId} 暂无资源资料`; return;}
    const name=resource.detail?.item?.name||resource.detail?.name||`物品 ${itemId}`;root.setAttribute('aria-label',name+' 详情');
    root.append(image);
    image.src = `/api/${resource.kind}/${itemId}/icon`;
  }).catch(() => {root.title = `物品 ${itemId} 资源读取失败`;});
  return root;
}

const itemDetailCache=new Map();
const itemTooltip=document.createElement('div');itemTooltip.className='gm-item-tooltip';itemTooltip.hidden=true;itemTooltip.setAttribute('role','tooltip');itemTooltip.id='gm-item-tooltip';itemTooltip.setAttribute('popover','manual');document.body.append(itemTooltip);
let hoveredIcon=null,tooltipSequence=0,tooltipHideTimer;
async function showItemTooltip(target){
  if(target.closest('[data-panel="inventory"]')){hideItemTooltip();return;}
  const id=target.dataset.itemId || target.src?.match(/\/api\/(?:equipment|items|stackables)\/(\d+)\/icon/)?.[1];if(!id||id==='0')return;
  clearTimeout(tooltipHideTimer);hoveredIcon?.removeAttribute('aria-describedby');hoveredIcon=target;target.setAttribute('aria-describedby',itemTooltip.id);const sequence=++tooltipSequence;
  itemTooltip.textContent='正在读取物品详情…';itemTooltip.hidden=false;if(typeof itemTooltip.showPopover==='function'&&!itemTooltip.matches(':popover-open'))itemTooltip.showPopover();positionItemTooltip(target);
  try{
    if(!itemDetailCache.has(id))itemDetailCache.set(id,getItemDisplay(id));
    const data=await itemDetailCache.get(id);if(sequence!==tooltipSequence)return;
    renderItemTooltip(data,id,target);
    positionItemTooltip(target);
  }catch(e){itemDetailCache.delete(id);if(sequence===tooltipSequence)itemTooltip.textContent=e.message;}
}

const equipmentStatLabels={
 'equipment physical attack':'物理攻击力','equipment magical attack':'魔法攻击力','separate attack':'独立攻击力','independent attack':'独立攻击力',
 'equipment physical defense':'物理防御力','equipment magical defense':'魔法防御力','physical attack':'力量','magical attack':'智力','physical defense':'体力','magical defense':'精神',
 'hp max':'HP 最大值','mp max':'MP 最大值','physical critical hit':'物理暴击','magical critical hit':'魔法暴击','attack speed':'攻击速度','cast speed':'施放速度','move speed':'移动速度',
 'attack success':'命中','hit recovery':'硬直','fire resistance':'火属性抗性','water resistance':'冰属性抗性','dark resistance':'暗属性抗性','light resistance':'光属性抗性',
 'fire attack':'火属性强化','water attack':'冰属性强化','dark attack':'暗属性强化','light attack':'光属性强化','all elemental attack':'所有属性强化','all elemental resistance':'所有属性抗性','inventory limit':'负重上限','hp regen speed':'HP 恢复','mp regen speed':'MP 恢复','anti evil':'抗魔值','equipment damage':'攻击强化','fame value':'冒险家名望'};
function tooltipSection(title){const section=document.createElement('section');section.className='tooltip-section';if(title){const h=document.createElement('h4');h.textContent=title;section.append(h);}itemTooltip.append(section);return section;}
function tooltipRow(parent,label,value){if(value===undefined||value===null||value==='')return;const row=document.createElement('div');row.className='tooltip-row';const name=document.createElement('span'),v=document.createElement('b');name.textContent=label;v.textContent=value;row.append(name,v);parent.append(row);}
function renderItemTooltip(data,id,target){
 itemTooltip.replaceChildren();itemTooltip.scrollTop=0;
 const head=tooltipSection('');head.classList.add('tooltip-heading');
 const src=target.tagName==='IMG'?target.src:target.querySelector('img')?.src;
 if(src){const icon=document.createElement('img');icon.src=src;icon.alt='';head.append(icon);}
 const title=document.createElement('strong');title.textContent=data.name||`物品 ${id}`;title.className=`rarity-${data.rarity??0}`;head.append(title);
 const f=data.fields||{},fmt=v=>Array.isArray(v)?v.join(' / '):v;
 const types={weapon:'武器',coat:'上衣',pants:'下装',shoulder:'头肩',waist:'腰带',shoes:'鞋',amulet:'项链',wrist:'手镯',ring:'戒指',support:'辅助装备','magic stone':'魔法石',earring:'耳环','title name':'称号',waste:'消耗品',material:'材料'};
 const meta=tooltipSection('');tooltipRow(meta,'品质 / 类型',`${['普通','高级','稀有','神器','史诗','勇者','传说','神话','太初'][data.rarity]??'未知'} · ${types[data.type]||data.type||'物品'}`);
 tooltipRow(meta,'等级要求',data.level);if(data.jobs!==undefined)tooltipRow(meta,'适用职业',jobNames.filter((_,i)=>Number(data.jobs)&(1<<i)).join('、')||'未标注');
 const attach=String(f['attach type']?.[0]||'').replace(/[\[\]]/g,'');tooltipRow(meta,'交易属性',({free:'普通',trade:'可交易',account:'账号绑定',sealing:'封装',seal:'封装'})[attach]||attach);
 tooltipRow(meta,'武器类别',({lbow:'长弓',cbow:'弩弓',bow:'弓',katana:'太刀',ssword:'短剑',lsword:'巨剑',club:'钝器',beamsword:'光剑'})[f['item group name']?.[0]]||fmt(f['item group name']));
 const stats=Object.entries(equipmentStatLabels).filter(([key])=>f[key]?.length);
 if(stats.length){const section=tooltipSection(f['level linear ability']?'成长装备参数（PVF原值）':'基础属性（PVF目录）');
 for(const [key,label]of stats)tooltipRow(section,label,fmt(f[key]));
 if(f['level linear ability']){const note=document.createElement('p');note.className='hint';note.textContent=`成长等级：${fmt(f['level linear ability'])}。多项数值为脚本成长参数，未按角色等级与装备品级换算。`;section.append(note);}}
 const seen=new Set();for(const [key,label]of [['level section explain','装备效果'],['detail explain','详细说明'],['basic explain','基础说明'],['explain','装备说明'],['flavor text','物品背景']]){
 const text=fmt(f[key])?.replace(/%%/g,'%').replace(/\\n/g,'\n');if(text&&!seen.has(text)){seen.add(text);const section=tooltipSection(label),p=document.createElement('p');appendItemText(p,text);section.append(p);}}
 if(data.description&&!seen.has(data.description)){const p=document.createElement('p');appendItemText(p,data.description);tooltipSection('物品说明').append(p);}
 for(const [key,label]of [['required skill','前置技能（职业 / 技能ID / 等级）'],['skill levelup','技能加成（PVF）'],['skill level up','技能加成（PVF）'],['elemental property','攻击属性'],['attack speed type','攻击速度类型'],['part set index','套装索引']])if(f[key]?.length)tooltipRow(tooltipSection(''),label,fmt(f[key]));
 const footer=tooltipSection('物品信息');tooltipRow(footer,'耐久度',data.durability);tooltipRow(footer,'重量（PVF原值）',fmt(f.weight));tooltipRow(footer,'商店价格',fmt(f.price));tooltipRow(footer,'出售价值',fmt(f.value));tooltipRow(footer,'修理价格',fmt(f['repair price']));tooltipRow(footer,'固定到期时间',fmt(f['expiration date']));tooltipRow(footer,'堆叠上限',data.stackLimit);tooltipRow(footer,'物品 ID',id);
 if(data.fields===null){const p=document.createElement('p');p.textContent='装备详情索引尚未更新。';footer.append(p);}
}
function positionItemTooltip(target){
 if(!target?.isConnected)return;
 const rect=(target.closest('button,[data-inventory-key]')||target).getBoundingClientRect(),width=itemTooltip.offsetWidth,viewport=document.documentElement.clientWidth;
 itemTooltip.style.maxHeight='';
 let left=rect.right+12,top;
 if(left+width>viewport-12)left=rect.left-width-12;
 if(left<12){
  // A narrow viewport has no room beside the item. Keep the scrollable tip off its click target.
  const below=Math.max(0,innerHeight-rect.bottom-24),above=Math.max(0,rect.top-24),placeBelow=below>=above;
  itemTooltip.style.maxHeight=`${placeBelow?below:above}px`;
  top=placeBelow?rect.bottom+12:rect.top-itemTooltip.offsetHeight-12;
 }else top=Math.max(12,Math.min(rect.top,innerHeight-itemTooltip.offsetHeight-12));
 itemTooltip.style.left=`${Math.max(12,Math.min(left,viewport-width-12))}px`;
 itemTooltip.style.top=`${Math.max(12,top)}px`;
}
function hideItemTooltip(){clearTimeout(tooltipHideTimer);hoveredIcon?.removeAttribute('aria-describedby');hoveredIcon=null;++tooltipSequence;if(typeof itemTooltip.hidePopover==='function'&&itemTooltip.matches(':popover-open'))itemTooltip.hidePopover();itemTooltip.hidden=true;}
function delayHideTooltip(){clearTimeout(tooltipHideTimer);tooltipHideTimer=setTimeout(hideItemTooltip,220);}
function appendItemText(parent,value){
 const text=String(value).replace(/%%/g,'%').replace(/\\n/g,'\n');let start=0,highlight=false;
 const append=run=>{if(!run)return;if(highlight){const span=document.createElement('span');span.className='tip-text-up';span.textContent=run;parent.append(span);}else parent.append(document.createTextNode(run));};
 for(const match of text.matchAll(/<\/?tst::([a-z][a-z0-9_]*)>/gi)){append(text.slice(start,match.index));highlight=!match[0].startsWith('</')&&match[1].toLowerCase()==='up_color';start=match.index+match[0].length;}append(text.slice(start));
}
document.addEventListener('pointerover',e=>{if(e.pointerType==='touch')return;if(itemTooltip.contains(e.target)){clearTimeout(tooltipHideTimer);return;}const icon=e.target.closest('[data-item-id]')||e.target.closest('img');if(icon&&icon!==hoveredIcon)showItemTooltip(icon);});
document.addEventListener('pointerout',e=>{if(hoveredIcon&&!hoveredIcon.contains(e.relatedTarget)&&!itemTooltip.contains(e.relatedTarget))delayHideTooltip();});
itemTooltip.addEventListener('pointerenter',()=>clearTimeout(tooltipHideTimer));itemTooltip.addEventListener('pointerleave',delayHideTooltip);
document.addEventListener('focusin',e=>{const icon=e.target.matches('[data-item-id]')?e.target:e.target.matches('[data-inventory-key]')?e.target.querySelector('[data-item-id]'):null;if(icon)showItemTooltip(icon);});
document.addEventListener('focusout',e=>{if(!itemTooltip.contains(e.relatedTarget))delayHideTooltip();});
document.addEventListener('scroll',e=>{if(itemTooltip.contains(e.target))return;if(hoveredIcon&&document.activeElement===hoveredIcon)positionItemTooltip(hoveredIcon);else hideItemTooltip();},true);
document.addEventListener('keydown',e=>{if(e.key==='Escape'&&!itemTooltip.hidden){hideItemTooltip();e.preventDefault();e.stopImmediatePropagation();}},true);
document.addEventListener('dnf110:character-selected',hideItemTooltip);
document.addEventListener('visibilitychange',()=>{if(document.hidden)hideItemTooltip();});
document.addEventListener('close',hideItemTooltip,true);
window.addEventListener('resize',()=>{if(hoveredIcon)positionItemTooltip(hoveredIcon);});
