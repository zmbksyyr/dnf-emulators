(()=>{

'use strict';
const api='/api/dungeon-rules';
const panel=document.querySelector('[data-panel="dungeon-rules"]');
const $=id=>panel.querySelector('#dr-'+id);
const PAGE=20;
const CATS={'leveling-candidate':'普通升级候选',raid:'团本',legion:'军团',advanced:'高级地下城',special:'特殊 / 机制保护',story:'剧情副本',unknown:'待识别',conflict:'证据冲突','special-linked':'关联保护'};
const CAT_ORDER=['leveling-candidate','story','special','raid','legion','advanced','unknown','conflict','special-linked'];
const BOSS_BAR=['跟随 PVF','开启','关闭'];
const STEP_NAMES=['生效范围','参数','确认保存'];
const COMBAT=[['attack','攻击倍率','同时调整怪物物理、魔法攻击属性。'],['attackSpeed','攻击速度倍率','调整原生攻击速度；不改变攻击欲望或技能冷却。'],['moveSpeed','移动速度倍率','调整怪物原生移动速度。']];
const SMALL_STATS=[['defense','小怪防御倍率','仅调整小怪物理、魔法防御；实际减伤按原生公式计算。']];
const BOSS_STATS=[['bossHp','BOSS 血量倍率','仅调整领主生命上限，存活领主保持当前血量比例。'],['bossDefense','BOSS 防御倍率','仅调整领主物理、魔法防御；不改变原生锁血或无敌机制。']];
const AI=[['attackWait','小怪攻击等待加速','仅普通小怪，2倍将原等待减半，达到原生安全下限后不再缩短；不改变技能冷却。'],['sight','小怪索敌范围倍率','仅普通小怪，扩大原生视野，不扩大攻击判定范围；BOSS使用下方独立设置，特殊怪物保持原版。']];
const AI_EXTRA=[['warlike','小怪好战性倍率','仅普通小怪，放大原生好战性数值；不等于每次攻击概率，仍受技能与AI条件限制。'],['skillCooldown','小怪技能冷却加速','仅普通小怪，2倍将原技能冷却减半；零冷却保持，正值最低1，不绕过动作或特殊锁定。']];
const BOSS_AI=[['bossAttackWait','BOSS 攻击等待加速','缩短领主原生攻击等待；思考间隔、动作和阶段等待仍按原生处理。'],['bossSight','BOSS 索敌范围倍率','调整领主原生视野，不扩大技能攻击区域；原视野很大时效果可能不明显。'],['bossWarlike','BOSS 好战性倍率','放大领主原生好战性；不等同攻击概率，不改变脚本随机条件。'],['bossSkillCooldown','BOSS 技能冷却加速','缩短领主常规技能冷却；特殊锁定、转阶段与演出时间保持原版。']];
const HITSTUN=[["hitRecovery", "小怪硬直恢复值倍率", "调整原生硬直恢复属性，不保证硬直时间按同比缩短。"], ["hitResistance", "小怪硬直抗性值倍率", "调整原生基础值，结果限制0～100；不是霸体或眩晕抗性，基值为0时乘倍仍为0。"], ["hitResistanceIncreaseTime", "小怪硬直抗性增长时间倍率", "调整抗性系统增长时间，2倍时间变长、0.5倍变短；原本关闭的系统保持关闭。"], ["hitResistanceDecreaseTime", "小怪硬直抗性衰减时间倍率", "调整抗性系统衰减时间，2倍时间变长、0.5倍变短；不清空当前累积状态。"], ["bossHitRecovery", "BOSS 硬直恢复值倍率", "调整原生硬直恢复属性，不保证硬直时间按同比缩短。"], ["bossHitResistance", "BOSS 硬直抗性值倍率", "调整原生基础值，结果限制0～100；不是霸体或眩晕抗性，基值为0时乘倍仍为0。"], ["bossHitResistanceIncreaseTime", "BOSS 硬直抗性增长时间倍率", "调整抗性系统增长时间，2倍时间变长、0.5倍变短；原本关闭的系统保持关闭。"], ["bossHitResistanceDecreaseTime", "BOSS 硬直抗性衰减时间倍率", "调整抗性系统衰减时间，2倍时间变长、0.5倍变短；不清空当前累积状态。"]];
const hitFactor=key=>HITSTUN.some(x=>x[0]===key);
const FACTORS=[...COMBAT,...SMALL_STATS,...BOSS_STATS,...AI,...AI_EXTRA,...BOSS_AI,...HITSTUN];
const supported=key=>BOSS_STATS.some(x=>x[0]===key)?separateStatsSupported:hitFactor(key)?hitstunSupported:BOSS_AI.some(x=>x[0]===key)?bossAiSupported:AI_EXTRA.some(x=>x[0]===key)?aiExtraSupported:AI.some(x=>x[0]===key)?aiSupported:combatSupported;
const USAGE=[["revive","复活币限制"],["potion","恢复药限制"]];
let usageSupported=false,separateStatsSupported=false;
let bossSupported=false,extendedSupported=false,combatSupported=false,aiSupported=false,aiExtraSupported=false,bossAiSupported=false,hitstunSupported=false;
let catalog=null,state=null,matches=[],coverage=new Map(),ruleCounts=new Map();
let draft=null,step=1,busy=false,draftDirty=false,showPicker=false,toastTimer=0;
let picker={q:'',kind:'',level:'',page:0};
let impact={q:'',rule:'',page:0};
let details=null,detailsTask=null,names={};
let parameterTab=0;

function toast(text,error){
  const el=$('toast');el.textContent=text;el.className=error?'show err':'show';
  clearTimeout(toastTimer);toastTimer=setTimeout(()=>{el.className='';},error?6500:3600);
}
async function request(path,method='GET',body){
  const r=await fetch(api+path,{method:method==='PUT'?'POST':method,cache:'no-store',
    headers:body?{'Content-Type':'application/json','X-GM-Request':'1'}:{},
    body:body?JSON.stringify(body):undefined});
  const data=await r.json().catch(()=>({error:'服务端返回了无法解析的内容（'+r.status+'）'}));
  if(!r.ok)throw Error(data.error||('请求失败（'+r.status+'）'));
  return data;
}
function guard(action){
  if(busy)return Promise.resolve();
  busy=true;panel.classList.add('busy');
  return Promise.resolve().then(action)
    .catch(e=>toast(e.message,true))
    .finally(()=>{busy=false;panel.classList.remove('busy');});
}
const pathOf=id=>catalog&&catalog.byId.get(id)?catalog.byId.get(id).path:'';
const stemOf=path=>{const file=(path||'').split('/').pop().replace(/\.dgn$/i,'');return file||'';};
const nameMeta=id=>names[String(id)]||null;
const nameOf=id=>{const row=nameMeta(id);return row&&row.name?row.name:(stemOf(pathOf(id))||('副本 '+id));};
const ruleById=id=>state&&state.rules.find(r=>r.id===id);
const catLabel=c=>CATS[c]||c;
const isSaved=()=>!!draft&&state.rules.some(r=>r.id===draft.id);

function blankDraft(){
  return{id:crypto.randomUUID(),name:'',enabled:true,mode:'below115',minLevel:1,maxLevel:114,dungeonIds:[],excludedIds:[],percent:300,maxRows:3,bossHpBar:0,smallHpBar:0,hpMode:"pvf",rowsMode:"pvf",reviveMode:"pvf",reviveLimit:3,potionMode:"pvf",potionLimit:5,bossHpMode:"pvf",bossHpPercent:100,bossDefenseMode:"pvf",bossDefensePercent:100};
}
// Materialize legacy shared values before editing either category: changing small
// monsters must not silently change Boss values in a pre-split rule.
function normalizeBossStats(r){
  for(const [key,mode,value] of [['bossHp',r.hpMode??'custom',r.percent],['bossDefense',r.defenseMode??'pvf',r.defensePercent??100]]){
    if(r[key+'Mode']==null||r[key+'Mode']==='inherit'){
      r[key+'Mode']=mode;r[key+'Percent']=value;
    }
  }
  return r;
}
function factorText(r,key){
  const value=normalizeBossStats({...r});
  return value[key+'Mode']==='custom'?(value[key+'Percent']/100)+' 倍':'跟随 PVF';
}
function scopeText(r){
  if(r.mode==='selected')return'只对指定的 '+r.dungeonIds.length+' 个副本';
  if(r.mode==='below115')return'入场等级 1～114（不含115）';
  return'入场等级 '+r.minLevel+'～'+r.maxLevel;
}
function parseIds(raw){
  const text=(raw||'').trim();if(!text)return[];
  if(!/^\d+(?:[\s,，]+\d+)*$/.test(text))throw Error('例外副本请填正整数，用逗号或空格分隔。');
  return Array.from(new Set(text.split(/[\s,，]+/).map(Number)));
}
function hitsOf(rule){
  return catalog.list.filter(d=>{
    if(rule.excludedIds.indexOf(d.id)>=0)return false;
    if(rule.mode==='below115')return d.minLevel!=null&&d.minLevel<115;
    if(rule.mode==='levels')return d.minLevel!=null&&d.minLevel>=rule.minLevel&&d.minLevel<=rule.maxLevel;
    return rule.dungeonIds.indexOf(d.id)>=0;
  });
}
function catBreakdown(list){
  const counts=new Map();
  for(const d of list)counts.set(d.category,(counts.get(d.category)||0)+1);
  return CAT_ORDER.filter(c=>counts.has(c)).map(c=>catLabel(c)+' '+counts.get(c)).join(' · ');
}
function setMatches(list){
  matches=list||[];coverage=new Map();ruleCounts=new Map();
  for(const m of matches){coverage.set(m.id,m);ruleCounts.set(m.ruleId,(ruleCounts.get(m.ruleId)||0)+1);}
}
async function fetchMatches(rules){
  const res=await request('/preview','POST',{revision:state.revision,catalogVersion:state.catalogVersion,rules});
  setMatches(res.matches);
}
function withDraft(){
  const list=structuredClone(state.rules);
  const copy=structuredClone(draft);
  copy.name=(copy.name||'').trim()||'未命名规则';
  const i=list.findIndex(r=>r.id===copy.id);
  if(i<0)list.push(copy);else list[i]=copy;
  return list;
}

/* ---------- 步骤条 ---------- */
function renderSteps(){
  const host=$('steps');host.replaceChildren();
  STEP_NAMES.forEach((name,i)=>{
    const n=i+1;
    const btn=document.createElement('button');
    btn.type='button';btn.className='step'+(step>n?' done':'');
    btn.setAttribute('aria-current',String(step===n));
    const num=document.createElement('span');num.className='n';num.textContent=step>n?'✓':String(n);
    const t=document.createElement('span');t.className='t';t.textContent=name;
    btn.append(num,t);
    btn.onclick=()=>{if(n<=step){step=n;renderSteps();renderStep();}};
    host.append(btn);
    if(i<STEP_NAMES.length-1){const s=document.createElement('span');s.className='sep';host.append(s);}
  });
}
function goto(n){step=n;renderSteps();renderStep();}
function renderStep(){
  const body=$('stepBody');body.replaceChildren();
  if(!draft)draft=blankDraft();
  if(step===1)renderStep1(body);else if(step===2)renderStep2(body);else renderStep3(body);
}

/* ---------- ① 生效范围 ---------- */
function renderStep1(body){
  const box=document.createElement('div');box.className='section';
  box.innerHTML='<h3>这条规则作用于哪些副本？</h3>';
  const minInput=document.createElement('input');minInput.type='number';minInput.min='1';minInput.max='200';
  minInput.value=String(draft.mode==='below115'?1:draft.minLevel);
  const maxInput=document.createElement('input');maxInput.type='number';maxInput.min='1';maxInput.max='200';
  maxInput.value=String(draft.mode==='below115'?114:draft.maxLevel);
  const applyRange=()=>{
    draft.minLevel=Number(minInput.value)||1;draft.maxLevel=Number(maxInput.value)||114;
    draft.mode=(draft.minLevel===1&&draft.maxLevel===114)?'below115':'levels';
    syncChoices();draftDirty=true;refreshEstimate();
  };
  minInput.oninput=applyRange;maxInput.oninput=applyRange;
  const range=document.createElement('span');range.className='inline';range.style.marginTop='8px';
  const to=document.createElement('span');to.textContent='至';range.append(minInput,to,maxInput);
  const sel=document.createElement('span');sel.className='inline';sel.style.marginTop='8px';
  const selInfo=document.createElement('span');selInfo.className='muted';
  const pickBtn=document.createElement('button');pickBtn.type='button';
  pickBtn.onclick=()=>{showPicker=!showPicker;renderStep();};
  sel.append(selInfo,pickBtn);
  const choices=[];
  const mk=(mode,title,desc,extra)=>{
    const label=document.createElement('label');label.className='choice';
    const radio=document.createElement('input');radio.type='radio';radio.name='mode';radio.value=mode;
    radio.onchange=()=>{
      if(mode==='selected'){showPicker=true;draft.mode='selected';}
      else{draft.mode=(minInput.value==='1'&&maxInput.value==='114')?'below115':'levels';showPicker=false;}
      draftDirty=true;renderStep();
    };
    const ct=document.createElement('span');ct.className='ct';
    ct.innerHTML='<b>'+title+'</b><small>'+desc+'</small>';
    label.append(radio,ct);
    if(extra)ct.append(extra);
    box.append(label);
    choices.push({mode,radio,label});
    return label;
  };
  mk('levels','按入场等级范围','副本自己的最低入场等级落在范围内即命中；与玩家等级无关。',range);
  mk('selected','只对指定副本','手工挑选要调整难度的副本，不限制选择数量。',sel);
  const syncChoices=()=>{
    const current=(draft.mode==='selected')?'selected':'levels';
    for(const c of choices){
      const on=c.mode===current;
      c.radio.checked=on;
      c.label.setAttribute('aria-checked',String(on));
    }
    minInput.disabled=draft.mode==='selected';maxInput.disabled=draft.mode==='selected';
    selInfo.textContent=draft.dungeonIds.length
      ?('已指定 '+draft.dungeonIds.length+' 个：'+draft.dungeonIds.slice(0,6).map(nameOf).join('、')+(draft.dungeonIds.length>6?'…':''))
      :'尚未指定副本';
    pickBtn.textContent=(draft.mode==='selected'||showPicker)?'收起选择面板':(draft.dungeonIds.length?'修改指定副本…':'选择副本…');
  };
  syncChoices();
  const estimate=document.createElement('div');estimate.className='estimate';estimate.id='dr-stepEstimate';
  box.append(estimate);
  const pickerHost=document.createElement('div');pickerHost.id='dr-pickerHost';
  box.append(pickerHost);
  body.append(box);
  if(draft.mode==='selected'||showPicker)renderPicker(pickerHost);
  refreshEstimate();
  const actions=document.createElement('div');actions.className='actions';
  const right=document.createElement('div');right.className='right';
  const next=document.createElement('button');next.className='primary';next.textContent='下一步：设置参数';
  next.onclick=()=>{
    if(draft.mode==='selected'&&!draft.dungeonIds.length){toast('请先选择至少一个副本。',true);return;}
    if(draft.mode!=='selected'&&!(draft.minLevel>=1&&draft.maxLevel<=200&&draft.minLevel<=draft.maxLevel)){toast('入场等级范围需在 1～200 且下限不大于上限。',true);return;}
    goto(2);
  };
  right.append(next);actions.append(document.createElement('span'),right);body.append(actions);
}
function refreshEstimate(){
  const el=$('stepEstimate');if(!el)return;
  if(draft.mode==='selected'&&!draft.dungeonIds.length){el.innerHTML='尚未选择副本，当前命中 <b>0</b> 个。';return;}
  const hits=hitsOf(draft);
  el.innerHTML='按当前范围预计命中 <b>'+hits.length.toLocaleString()+'</b> 个副本。'+
    (hits.length?'<div class="cats">分类分布：'+catBreakdown(hits)+'</div>':'')+
    (draft.mode!=='selected'?'<div class="cats">等级未知的 5 个副本不会按等级命中，需要时用“只对指定副本”单独加入。</div>':'');
}
function pickerRows(){
  const q=picker.q.trim().toLowerCase(),lv=picker.level?Number(picker.level):null;
  return catalog.list.filter(d=>{
    if(picker.kind&&d.category!==picker.kind)return false;
    if(lv!=null&&!(d.minLevel!=null&&d.minLevel<=lv))return false;
    if(q&&!(d.id+' '+d.path+' '+nameOf(d.id)).toLowerCase().includes(q))return false;
    return true;
  });
}
function renderPicker(host){
  const wrap=document.createElement('div');wrap.className='picker';
  const head=document.createElement('div');head.className='inline';head.style.justifyContent='space-between';
  const title=document.createElement('strong');title.textContent='选择副本';
  const close=document.createElement('button');close.type='button';close.className='ghost';close.textContent='收起';
  close.onclick=()=>{showPicker=false;renderStep();};
  head.append(title,close);wrap.append(head);
  const filters=document.createElement('div');filters.className='filters';filters.style.marginTop='10px';
  const mkField=(label,control)=>{const l=document.createElement('label');l.className='field';l.textContent=label;l.append(control);return l;};
  const qi=document.createElement('input');qi.type='search';qi.value=picker.q;qi.placeholder='例如：5、Act1、SunderLand';
  qi.oninput=()=>{picker.q=qi.value;picker.page=0;renderPickerRows();};
  const ks=document.createElement('select');ks.append(new Option('全部分类',''));
  for(const c of CAT_ORDER)if(catalog.list.some(d=>d.category===c))ks.append(new Option(catLabel(c),c));
  ks.value=picker.kind;ks.onchange=()=>{picker.kind=ks.value;picker.page=0;renderPickerRows();};
  const li=document.createElement('input');li.type='number';li.min='1';li.max='200';li.value=picker.level;li.placeholder='不限';
  li.oninput=()=>{picker.level=li.value;picker.page=0;renderPickerRows();};
  filters.append(mkField('搜索副本 ID 或路径',qi),mkField('分类',ks),mkField('入场等级不超过',li));
  wrap.append(filters);
  const bar=document.createElement('div');bar.className='inline';bar.style.marginTop='10px';bar.style.justifyContent='space-between';
  const info=document.createElement('span');info.className='muted';info.id='dr-pickInfo';
  const tools=document.createElement('span');tools.className='inline';
  const all=document.createElement('button');all.type='button';all.textContent='全选当前筛选结果';
  all.onclick=()=>{
    for(const d of pickerRows()){
      if(draft.dungeonIds.indexOf(d.id)<0)draft.dungeonIds.push(d.id);
    }
    draftDirty=true;renderStep();
  };
  const clear=document.createElement('button');clear.type='button';clear.textContent='清空已选';
  clear.onclick=()=>{draft.dungeonIds=[];draftDirty=true;renderStep();};
  const done=document.createElement('button');done.type='button';done.className='primary';done.textContent='完成选择';
  done.onclick=()=>{showPicker=false;if(draft.dungeonIds.length)draft.mode='selected';renderStep();};
  tools.append(all,clear,done);bar.append(info,tools);wrap.append(bar);
  const tablewrap=document.createElement('div');tablewrap.className='tablewrap';
  tablewrap.innerHTML='<table><thead><tr><th style="width:38px"></th><th>副本</th><th style="width:92px">入场等级</th><th style="width:150px">分类</th><th style="width:70px"></th></tr></thead><tbody id="dr-pickRows"></tbody></table>';
  wrap.append(tablewrap);
  const pager=document.createElement('div');pager.className='pager';
  const count=document.createElement('span');count.id='dr-pickCount';
  const nav=document.createElement('span');nav.className='nav';
  const prev=document.createElement('button');prev.type='button';prev.id='dr-pickPrev';prev.textContent='上一页';
  prev.onclick=()=>{picker.page--;renderPickerRows();};
  const next=document.createElement('button');next.type='button';next.id='dr-pickNext';next.textContent='下一页';
  next.onclick=()=>{picker.page++;renderPickerRows();};
  nav.append(prev,next);pager.append(count,nav);wrap.append(pager);
  host.append(wrap);
  renderPickerRows();
}
function renderPickerRows(){
  const rows=$('pickRows');if(!rows)return;
  const list=pickerRows(),pages=Math.max(1,Math.ceil(list.length/PAGE));
  picker.page=Math.max(0,Math.min(picker.page,pages-1));
  rows.replaceChildren();
  for(const d of list.slice(picker.page*PAGE,picker.page*PAGE+PAGE)){
    const tr=document.createElement('tr');
    const td0=document.createElement('td');
    const cb=document.createElement('input');cb.type='checkbox';cb.checked=draft.dungeonIds.indexOf(d.id)>=0;
    cb.onchange=()=>{
      if(cb.checked){
        draft.dungeonIds.push(d.id);
      } else draft.dungeonIds=draft.dungeonIds.filter(x=>x!==d.id);
      draftDirty=true;const info=$('pickInfo');
      if(info)info.textContent='已选 '+draft.dungeonIds.length+' 个副本 · 当前筛选 '+pickerRows().length+' 个';
      refreshEstimate();
    };
    td0.append(cb);
    const td1=document.createElement('td');td1.className='pathcell';
    const strong=document.createElement('strong');strong.textContent=nameOf(d.id);td1.append(strong);
    const small=document.createElement('small');small.textContent='副本 '+d.id+' · '+d.path;td1.append(small);
    const td2=document.createElement('td');td2.textContent=d.minLevel==null?'未知':d.minLevel+' 级';
    const td3=document.createElement('td');const badge=document.createElement('span');
    badge.className='badge '+d.category;badge.textContent=catLabel(d.category);td3.append(badge);
    const td4=document.createElement('td');const detail=document.createElement('button');
    detail.type='button';detail.className='ghost';detail.textContent='详情';detail.onclick=()=>openDetail(d.id);td4.append(detail);
    tr.append(td0,td1,td2,td3,td4);rows.append(tr);
  }
  const info=$('pickInfo');if(info)info.textContent='已选 '+draft.dungeonIds.length+' 个副本 · 当前筛选 '+list.length+' 个';
  const count=$('pickCount');if(count)count.textContent='第 '+(picker.page+1)+' / '+pages+' 页';
  const prev=$('pickPrev'),next=$('pickNext');
  if(prev)prev.disabled=picker.page===0;
  if(next)next.disabled=picker.page>=pages-1;
}

function combatText(r){return FACTORS.map(([key,label])=>label+' '+factorText(r,key)).join(' · ');}
function usageText(r,key){return r[key+'Mode']==='disabled'?'禁止使用':r[key+'Mode']==='custom'?'最多 '+r[key+'Limit']+' 次':'原版规则';}
function hpText(r){return r.hpMode==='pvf'?'跟随 PVF':(r.percent/100)+' 倍';}
function rowsText(r){return r.rowsMode==='pvf'?'跟随 PVF':r.maxRows+' 层';}
function validateValues(){
  if(!extendedSupported)throw Error('请先更新服务端，再重新读取规则。');
  if(!Number.isInteger(draft.percent)||draft.percent<100||draft.percent>2147483647)throw Error('倍率至少1，最多两位小数；超出客户端数值范围（21474836.47倍）。');
  for(const [key,label] of USAGE){const mode=draft[key+'Mode']??'pvf',n=draft[key+'Limit']??(key==='revive'?3:5);if(!['pvf','disabled','custom'].includes(mode)||!Number.isInteger(n)||n<1||n>9999)throw Error(label+'次数须为1～9999的整数。');if(!usageSupported&&mode!=='pvf')throw Error('请先更新服务端，再配置使用次数。');}
  for(const [key,label] of FACTORS){const n=draft[key+'Percent']??100;if(!Number.isInteger(n)||n<(hitFactor(key)?1:100)||n>2147483647)throw Error(label+'至少'+(hitFactor(key)?'0.01':'1')+'，最多两位小数，且不能超出客户端数值范围。');if(!supported(key)&&draft[key+'Mode']==='custom')throw Error('请先更新服务端，再配置战斗倍率。');}
  if(!Number.isInteger(draft.maxRows)||draft.maxRows<1||draft.maxRows>2147483647)throw Error('层数需为正整数；超出客户端数值范围（2147483647层）。');
}
function openExcludedPicker(){
  const selected=new Set(draft.excludedIds);let page=0;
  const dialog=document.createElement('dialog');dialog.style.padding='20px';panel.append(dialog);
  const title=document.createElement('h3');title.textContent='选择例外副本';
  const search=document.createElement('input');search.type='search';search.placeholder='搜索副本名称、ID 或路径';search.setAttribute('aria-label','搜索例外副本');
  const info=document.createElement('p');info.className='muted';
  const list=document.createElement('div');list.className='tablewrap';
  const nav=document.createElement('div');nav.className='actions';
  const prev=document.createElement('button'),next=document.createElement('button'),cancel=document.createElement('button'),done=document.createElement('button');
  prev.textContent='上一页';next.textContent='下一页';cancel.textContent='取消';done.textContent='确定选择';done.className='primary';
  const clear=document.createElement('button');clear.textContent='清空已选';clear.onclick=()=>{selected.clear();render();};
  const render=()=>{
    const q=search.value.trim().toLowerCase();const rows=catalog.list.filter(d=>(nameOf(d.id)+' '+d.id+' '+d.path).toLowerCase().includes(q));
    const pages=Math.max(1,Math.ceil(rows.length/PAGE));page=Math.max(0,Math.min(page,pages-1));
    info.textContent='已选 '+selected.size+' 个 · 筛选 '+rows.length+' 个 · 第 '+(page+1)+' / '+pages+' 页';list.replaceChildren();
    for(const d of rows.slice(page*PAGE,(page+1)*PAGE)){
      const label=document.createElement('label');label.className='choice';
      const cb=document.createElement('input');cb.type='checkbox';cb.checked=selected.has(d.id);
      const text=document.createElement('span');text.textContent=nameOf(d.id)+' · ID '+d.id+' · '+(d.minLevel==null?'等级未知':d.minLevel+'级');
      cb.onchange=()=>{if(cb.checked){selected.add(d.id);}else selected.delete(d.id);render();};
      label.append(cb,text);list.append(label);
    }
    prev.disabled=page===0;next.disabled=page===pages-1;
  };
  search.oninput=()=>{page=0;render();};prev.onclick=()=>{page--;render();};next.onclick=()=>{page++;render();};
  cancel.onclick=()=>dialog.close();done.onclick=()=>{draft.excludedIds=[...selected];draftDirty=true;dialog.close();renderStep();};
  dialog.addEventListener('close',()=>dialog.remove());nav.append(prev,next,clear,cancel,done);dialog.append(title,search,info,list,nav);render();dialog.showModal();search.focus();
}

/* ---------- ② 参数 ---------- */
function renderStep2(body){
  const box=document.createElement('div');box.className='section';
  const heading=document.createElement('h3');
  heading.textContent=isSaved()?'正在编辑：'+draft.name:'参数';box.append(heading);
  const grid=document.createElement('div');grid.className='two';
  const nameI=document.createElement('input');nameI.maxLength=60;nameI.value=draft.name;nameI.placeholder='例如：前期升级血量';
  nameI.oninput=()=>{draft.name=nameI.value;draftDirty=true;};
  const nameL=document.createElement('label');nameL.className='field';nameL.textContent='规则名称';nameL.append(nameI);
  const scopeI=document.createElement('input');scopeI.value=scopeText(draft);scopeI.disabled=true;
  const scopeL=document.createElement('label');scopeL.className='field';scopeL.textContent='生效范围（上一步设置）';scopeL.append(scopeI);
  grid.append(nameL,scopeL);box.append(grid);
  const pctI=document.createElement('input');pctI.type='number';pctI.min='1';pctI.step='0.01';pctI.value=String(draft.percent/100);
  pctI.oninput=()=>{draft.percent=Math.round((Number(pctI.value)||0)*100);draftDirty=true;updateEstimate2();};
  const pctL=document.createElement('label');pctL.className='field';pctL.textContent=separateStatsSupported?'小怪血量倍率':'血量倍率（Boss与小怪共用）';pctI.setAttribute('aria-label',pctL.textContent);pctL.append(pctI);
  const rowsI=document.createElement('input');rowsI.type='number';rowsI.min='1';rowsI.value=String(draft.maxRows);
  rowsI.oninput=()=>{draft.maxRows=Number(rowsI.value)||0;draftDirty=true;};
  const rowsL=document.createElement('label');rowsL.className='field';rowsL.textContent='血条层数上限';rowsL.append(rowsI);
  const modeControl=(label,input,key,fallback)=>{
    const select=document.createElement('select');select.add(new Option('跟随 PVF','pvf'));select.add(new Option('自定义','custom'));
    select.value=draft[key]||'custom';select.disabled=!extendedSupported;
    const sync=()=>{input.disabled=select.value==='pvf';input.hidden=input.disabled;};sync();
    select.onchange=()=>{draft[key]=select.value;if(key==='hpMode'&&!(draft.percent>=100))draft.percent=100;if(key==='rowsMode'&&!(draft.maxRows>=1))draft.maxRows=1;input.value=key==='hpMode'?draft.percent/100:draft.maxRows;sync();draftDirty=true;};
    label.insertBefore(select,input);
    const help=document.createElement('small');help.textContent=fallback;label.append(help);
  };
  modeControl(pctL,pctI,'hpMode','跟随 PVF 保留原始血量；自定义取消100倍限制，最多两位小数。');
  modeControl(rowsL,rowsI,'rowsMode','跟随 PVF 不限制原生层数；自定义取消10层限制，只限制显示，不增加实际血量。');
  const bossSelect=document.createElement('select');
  BOSS_BAR.forEach((label,value)=>bossSelect.add(new Option(label,String(value))));
  bossSelect.value=String(draft.bossHpBar||0);
  bossSelect.disabled=!bossSupported;
  bossSelect.onchange=()=>{draft.bossHpBar=Number(bossSelect.value);draftDirty=true;};
  const bossLabel=document.createElement('label');bossLabel.className='field';bossLabel.textContent='BOSS 总血条整合';bossLabel.append(bossSelect);
  const bossHint=document.createElement('small');bossHint.textContent='控制领主大血条下方的细红总血条，不改变实际血量。跟随副本保留原生规则；特殊血条保持原样。需要新版客户端补丁。';if(!bossSupported)bossHint.textContent="服务端尚未更新，暂不能配置总血条；更新后点击重新读取。";bossLabel.append(bossHint);


  const smallSelect=document.createElement('select');BOSS_BAR.forEach((label,value)=>smallSelect.add(new Option(label,String(value))));
  smallSelect.value=String(draft.smallHpBar||0);smallSelect.disabled=!extendedSupported;
  smallSelect.onchange=()=>{draft.smallHpBar=Number(smallSelect.value);draftDirty=true;};
  const smallLabel=document.createElement('label');smallLabel.className='field';smallLabel.textContent='小怪总血条整合';smallLabel.append(smallSelect);
  const smallHint=document.createElement('small');smallHint.textContent='独立控制普通小怪的细红总血条，特殊血条保留原生处理。';smallLabel.append(smallHint);
  const tabs=document.createElement('div');tabs.className='parameter-tabs';tabs.setAttribute('role','tablist');tabs.setAttribute('aria-label','参数分类');box.append(tabs);
  const groups=[];
  const selectTab=index=>{
    parameterTab=index;
    groups.forEach((g,i)=>{g.section.hidden=i!==index;g.button.setAttribute('aria-selected',String(i===index));g.button.tabIndex=i===index?0:-1;});
  };
  const group=(title,description)=>{
    const section=document.createElement('section');section.className='parameter-group';
    const index=groups.length;
    section.id='dr-parameter-panel-'+index;section.setAttribute('role','tabpanel');section.setAttribute('aria-labelledby','dr-parameter-tab-'+index);
    const button=document.createElement('button');button.type='button';button.id='dr-parameter-tab-'+index;button.textContent=title;button.setAttribute('role','tab');button.setAttribute('aria-controls',section.id);
    button.onclick=()=>selectTab(index);
    button.onkeydown=e=>{let next;if(e.key==='ArrowRight')next=(index+1)%groups.length;else if(e.key==='ArrowLeft')next=(index+groups.length-1)%groups.length;else if(e.key==='Home')next=0;else if(e.key==='End')next=groups.length-1;else return;e.preventDefault();selectTab(next);groups[next].button.focus();};
    tabs.append(button);groups.push({section,button});
    const h=document.createElement('h4');h.textContent=title;
    const note=document.createElement('p');note.className='muted';note.textContent=description;
    const fields=document.createElement('div');fields.className='two';
    section.append(h,note,fields);box.append(section);return fields;
  };
  const common=group('通用','同时作用于小怪和 BOSS。血量与防御请分别在小怪、BOSS页签中配置。');
  common.append(rowsL);
  const addFactors=(target,factors)=>{
  for(const [key,title,help] of factors){
    draft[key+'Mode']??='pvf';draft[key+'Percent']??=100;
    const label=document.createElement('label');label.className='field';label.textContent=title;
    const mode=document.createElement('select');mode.add(new Option('跟随 PVF','pvf'));mode.add(new Option('自定义','custom'));
    mode.value=draft[key+'Mode'];mode.disabled=!supported(key);mode.setAttribute('aria-label',title+'模式');
    const input=document.createElement('input');input.type='number';input.min=hitFactor(key)?'0.01':'1';input.step='0.01';input.value=String(draft[key+'Percent']/100);input.setAttribute('aria-label',title);
    const sync=()=>{input.disabled=!supported(key)||mode.value==='pvf';input.hidden=input.disabled;};sync();
    mode.onchange=()=>{draft[key+'Mode']=mode.value;draftDirty=true;sync();};
    input.oninput=()=>{draft[key+'Percent']=Math.round(Number(input.value)*100);draftDirty=true;};
    const hint=document.createElement('small');hint.textContent=supported(key)?help+((key==='attackWait'||key==='skillCooldown'||key==='bossAttackWait'||key==='bossSkillCooldown')?' 1=原版，1.5=原时间÷1.5。':' 1=原版，1.5=原值×1.5。'):'请更新服务端后重新读取规则。';
    label.append(mode,input,hint);target.append(label);
  }
  };
  addFactors(common,COMBAT);
  const usageFields=group('使用次数','下次进入生效，换房不重置；特殊挑战重进同一地下城保留额度。原版更严格的限制仍有效；恢复药范围沿用游戏的限用药剂清单，配套客户端补丁显示实际剩余/上限。');
  for(const [key,title] of USAGE){
    draft[key+'Mode']??='pvf';draft[key+'Limit']??=key==='revive'?3:5;
    const label=document.createElement('label');label.className='field';label.textContent=title;
    const mode=document.createElement('select');mode.setAttribute('aria-label',title+'模式');
    for(const [value,text] of [['pvf','原版规则'],['disabled','禁止使用'],['custom','自定义次数']])mode.add(new Option(text,value));
    mode.value=draft[key+'Mode'];mode.disabled=!usageSupported;
    const input=document.createElement('input');input.type='number';input.min='1';input.max='9999';input.step='1';input.value=draft[key+'Limit'];input.setAttribute('aria-label',title+'次数');
    const sync=()=>{input.hidden=mode.value!=='custom';input.disabled=!usageSupported||input.hidden;};sync();
    mode.onchange=()=>{draft[key+'Mode']=mode.value;draftDirty=true;sync();};
    input.oninput=()=>{draft[key+'Limit']=Number(input.value);draftDirty=true;};
    const hint=document.createElement('small');hint.textContent=usageSupported?'成功使用后计数；禁止使用不会扣除库存。':'请更新服务端后重新读取规则。';
    label.append(mode,input,hint);usageFields.append(label);
  }

  const subgroup=(target,title)=>{const h=document.createElement('h5');h.className='parameter-subheading';h.textContent=title;target.append(h);};
  const small=group('小怪','普通小怪的独立设置；BOSS 不受本区参数影响。');
  subgroup(small,'血量与防御');small.append(pctL);addFactors(small,SMALL_STATS);
  small.append(smallLabel);
  subgroup(small,'攻击行为');addFactors(small,[...AI,...AI_EXTRA]);
  subgroup(small,'受击与硬直');addFactors(small,HITSTUN.filter(([key])=>!key.startsWith('boss')));
  const boss=group('BOSS','BOSS 的独立设置；特殊机制仍遵循各参数说明。');
  subgroup(boss,'血量与防御');addFactors(boss,BOSS_STATS);
  boss.append(bossLabel);
  subgroup(boss,'攻击行为');addFactors(boss,BOSS_AI);
  subgroup(boss,'受击与硬直');addFactors(boss,HITSTUN.filter(([key])=>key.startsWith('boss')));
  selectTab(parameterTab);
  const det=document.createElement('details');det.style.marginTop='14px';
  const sum=document.createElement('summary');sum.textContent='例外副本（本条规则不适用）';det.append(sum);
  const chooseExcluded=document.createElement('button');chooseExcluded.type='button';chooseExcluded.style.marginTop='8px';
  chooseExcluded.textContent='选择例外副本（已选 '+draft.excludedIds.length+' 个）';chooseExcluded.onclick=()=>openExcludedPicker();det.append(chooseExcluded);
  const selectedNames=document.createElement('p');selectedNames.className='muted';selectedNames.textContent=draft.excludedIds.map(id=>nameOf(id)+'（'+id+'）').join('、')||'未设置例外副本';det.append(selectedNames);
  const tip=document.createElement('small');tip.textContent='排除只影响这一条规则，排在后面的规则仍可能命中它们。';det.append(tip);
  box.append(det);
  const est=document.createElement('div');est.className='estimate';est.id='dr-stepEstimate2';est.style.marginTop='14px';
  box.append(est);body.append(box);
  updateEstimate2();
  const actions=document.createElement('div');actions.className='actions';
  const back=document.createElement('button');back.type='button';back.textContent='上一步';back.onclick=()=>goto(1);
  const right=document.createElement('div');right.className='right';
  const next=document.createElement('button');next.className='primary';next.textContent='下一步：确认保存';
  next.onclick=()=>{
    if(!draft.name.trim()){toast('请填写规则名称。',true);return;}
    try{validateValues();}catch(e){toast(e.message,true);return;}
    goto(3);
  };
  right.append(next);actions.append(back,right);body.append(actions);
}
function updateEstimate2(){
  const est=$('stepEstimate2');if(!est)return;
  const hits=hitsOf(draft);
  est.innerHTML='这条规则覆盖 <b>'+hits.length.toLocaleString()+'</b> 个副本。'+(hits.length?'<div class="cats">'+catBreakdown(hits)+'</div>':'');
}

/* ---------- ③ 确认保存 ---------- */
function renderStep3(body){
  const hits=hitsOf(draft);
  const box=document.createElement('div');box.className='section';
  box.innerHTML='<h3>确认</h3>';
  const facts=document.createElement('div');facts.className='facts';
  const fact=(k,v)=>{const b=document.createElement('div');const s=document.createElement('small');s.textContent=k;
    const t=document.createElement('strong');t.textContent=v;b.append(s,t);facts.append(b);};
  fact('规则名称',draft.name||'（未命名）');
  fact('生效范围',scopeText(draft));
  fact('BOSS 总血条整合',BOSS_BAR[draft.bossHpBar||0]);
  fact('小怪总血条整合',BOSS_BAR[draft.smallHpBar||0]);
  fact('小怪血量倍率',hpText(draft));
  fact('血条层数上限',rowsText(draft));
  for(const [key,label] of FACTORS)fact(label,factorText(draft,key));
  for(const [key,label] of USAGE)fact(label,usageText(draft,key));
  fact('例外副本',draft.excludedIds.length?draft.excludedIds.length+' 个':'无');
  box.append(facts);
  const est=document.createElement('div');est.className='estimate';est.style.marginTop='12px';
  est.innerHTML='本条规则覆盖 <b>'+hits.length.toLocaleString()+'</b> 个副本。'+(hits.length?'<div class="cats">'+catBreakdown(hits)+'</div>':'');
  box.append(est);
  const serv=document.createElement('div');serv.className='estimate';serv.id='dr-serverPreview';serv.style.marginTop='10px';
  serv.textContent='正在按服务端规则顺序计算…';
  box.append(serv);
  body.append(box);
  const actions=document.createElement('div');actions.className='actions';
  const back=document.createElement('button');back.type='button';back.textContent='上一步';back.onclick=()=>goto(2);
  const right=document.createElement('div');right.className='right';
  const impactBtn=document.createElement('button');impactBtn.type='button';impactBtn.textContent='查看命中清单';impactBtn.onclick=()=>openImpact();
  const save=document.createElement('button');save.className='primary';save.textContent='保存规则';save.onclick=()=>saveDraft();
  right.append(impactBtn,save);actions.append(back,right);body.append(actions);
  guard(async()=>{
    const list=withDraft();
    const res=await request('/preview','POST',{revision:state.revision,catalogVersion:state.catalogVersion,rules:list});
    const all=res.matches||[];
    const mine=all.filter(m=>m.ruleId===draft.id);
    const index=list.findIndex(r=>r.id===draft.id);
    const earlier=list.slice(0,index).filter(r=>r.enabled).length;
    const el=$('serverPreview');if(!el)return;
    if(isSaved()){
      const shadow=hits.length-mine.length;
      el.innerHTML='服务端按顺序计算：实际采用本条规则的有 <b>'+mine.length.toLocaleString()+'</b> 个副本'+
        (shadow>0?('（前 '+earlier+' 条启用规则优先，其余 '+shadow.toLocaleString()+' 个被更靠前的规则接管）'):'')+'。';
    }else{
      el.innerHTML='服务端按顺序计算：保存并排在最后时，本条规则会接管 <b>'+mine.length.toLocaleString()+'</b> 个副本'+
        (mine.length<hits.length?('，其余 '+(hits.length-mine.length).toLocaleString()+' 个已由现有规则覆盖或排除'):'')+'。';
    }
  });
}
async function saveDraft(){
  let rule;
  try{
    if(!draft.name.trim())throw Error('请填写规则名称。');
    validateValues();
    if(draft.mode==='selected'&&!draft.dungeonIds.length)throw Error('请先选择至少一个副本。');
    if(draft.mode!=='selected'&&!(draft.minLevel>=1&&draft.maxLevel<=200&&draft.minLevel<=draft.maxLevel))throw Error('入场等级范围需在 1～200 且下限不大于上限。');
    rule=structuredClone(draft);rule.name=rule.name.trim();
  }catch(e){toast(e.message,true);return;}
  await guard(async()=>{
    const res=await request('/state','PUT',{revision:state.revision,catalogVersion:state.catalogVersion,rules:withDraft()});
    state=res.state;await fetchMatches(state.rules);
    draft=blankDraft();step=1;draftDirty=false;showPicker=false;
    renderSteps();renderStep();renderRules();renderStatus();
    toast('规则已保存到服务端。');
  });
}

/* ---------- 已保存规则 ---------- */
function renderRules(){
  const host=$('rules');host.replaceChildren();
  $('rulesSummary').textContent=state.rules.length?('共 '+state.rules.length+' 条 · 命中 '+matches.length.toLocaleString()+' 个副本'):'';
  if(!state.rules.length){
    const e=document.createElement('div');e.className='empty-rules';
    e.innerHTML='还没有规则。<br><small>用上面的三步建立第一条：选范围 → 设参数 → 确认保存。</small>';
    host.append(e);return;
  }
  state.rules.forEach((r,i)=>{
    const box=document.createElement('article');
    box.className='rule'+(!r.enabled?' off':'')+(draft&&draft.id===r.id?' editing':'');
    const head=document.createElement('h3');
    const no=document.createElement('span');no.className='no';no.textContent=String(i+1);head.append(no);
    const title=document.createElement('span');title.textContent=r.name;head.append(title);
    const st=document.createElement('span');st.className='state'+(r.enabled?'':' off');st.textContent=r.enabled?'启用':'停用';head.append(st);
    const scope=document.createElement('p');scope.className='scope';
    scope.innerHTML=scopeText(r)+' · '+combatText(r)+' · 小怪血量 <b>'+hpText(r)+'</b> · 血条 '+rowsText(r)+' · 命中 <b>'+(ruleCounts.get(r.id)||0).toLocaleString()+'</b> 个'
      +(r.excludedIds.length?(' · 排除 '+r.excludedIds.length+' 个'):'');
    scope.append(document.createTextNode(' · BOSS 总血条：'+BOSS_BAR[r.bossHpBar||0]+' · 小怪总血条：'+BOSS_BAR[r.smallHpBar||0]));
    scope.append(document.createTextNode(' · '+USAGE.map(([key,label])=>label+'：'+usageText(r,key)).join(' · ')));
    const foot=document.createElement('footer');
    const mk=(label,cls,fn)=>{const b=document.createElement('button');b.type='button';b.className=cls||'';b.textContent=label;b.onclick=fn;foot.append(b);return b;};
    mk('编辑',null,()=>{
      if(draftDirty&&!confirm('放弃当前未保存的编辑？'))return;
      draft=structuredClone(r);if(separateStatsSupported)normalizeBossStats(draft);step=2;draftDirty=false;showPicker=false;
      renderSteps();renderStep();renderRules();
      $('steps').scrollIntoView({behavior:'instant',block:'start'});
      $('stepBody').querySelector('input').focus({preventScroll:true});
    });
    mk('命中清单',null,()=>{impact.rule=r.id;impact.page=0;openImpact();});
    const up=mk('上移',null,()=>{const l=structuredClone(state.rules);const t=l[i-1];l[i-1]=l[i];l[i]=t;persist(l,'顺序已保存。');});
    up.disabled=i===0;
    const down=mk('下移',null,()=>{const l=structuredClone(state.rules);const t=l[i+1];l[i+1]=l[i];l[i]=t;persist(l,'顺序已保存。');});
    down.disabled=i===state.rules.length-1;
    mk(r.enabled?'停用':'启用',null,()=>{const l=structuredClone(state.rules);l[i].enabled=!l[i].enabled;persist(l,r.enabled?'已停用该规则。':'已启用该规则。');});
    mk('删除','danger',()=>{if(!confirm('删除规则“'+r.name+'”？服务端仍保留上一版备份。'))return;const l=structuredClone(state.rules);l.splice(i,1);persist(l,'规则已删除。');});
    box.append(head,scope,foot);host.append(box);
  });
}
async function persist(list,message){
  await guard(async()=>{
    const res=await request('/state','PUT',{revision:state.revision,catalogVersion:state.catalogVersion,rules:list});
    state=res.state;await fetchMatches(state.rules);
    renderRules();renderStatus();
    if(step===3&&isSaved())renderStep();
    toast(message);
  });
}
function renderStatus(){
  $('saveState').textContent='已保存 · '+state.rules.length+' 条规则';
  $('saveState').className='pill ok';
}

/* ---------- 详情 / 命中清单 ---------- */
async function ensureDetails(){
  if(details)return details;
  if(!detailsTask)detailsTask=request('/details');
  let raw;
  try{raw=await detailsTask;}
  catch(error){detailsTask=null;throw error;}
  const byId=new Map();for(const d of(raw.dungeons||[]))byId.set(d.id,d);
  details={meta:raw,byId:byId};
  return details;
}
async function openDetail(id){
  const d=catalog.byId.get(id);
  $('detailTitle').textContent=nameMeta(id)&&nameMeta(id).name?nameMeta(id).name:('副本 '+id);
  $('detailSub').textContent='副本 '+id+' · '+d.path;
  const body=$('detailBody');body.replaceChildren();
  const facts=document.createElement('div');facts.className='facts';
  const fact=(k,v)=>{const b=document.createElement('div');const s=document.createElement('small');s.textContent=k;
    const t=document.createElement('strong');t.textContent=v;b.append(s,t);facts.append(b);};
  fact('自动分类',catLabel(d.category));
  fact('最低入场等级',d.minLevel==null?'未知':d.minLevel+' 级');
  fact('非任务布局',d.ordinaryMazeIndexes.length?d.ordinaryMazeIndexes.join('、'):'无');
  fact('显示名来源',nameMeta(id)?(nameMeta(id).nameSource||'客户端 当前客户端串表'):'无官方名，用文件名');
  const cov=coverage.get(id);
  fact('当前状态',cov?(((ruleById(cov.ruleId)||{}).name||'规则')+' · '+(cov.percent/100)+'倍'):'未命中规则，保持原版');
  body.append(facts);
  const note=document.createElement('p');note.className='muted';note.textContent='正在读取分类依据…';body.append(note);
  $('detailDialog').showModal();
  try{
    const info=await ensureDetails(),x=info.byId.get(id);
    note.remove();
    if(!x){const p=document.createElement('p');p.className='muted';p.textContent='这份快照没有该副本的补充信息。';body.append(p);return;}
    const extra=document.createElement('div');extra.className='facts';
    const f2=(k,v)=>{const b=document.createElement('div');const s=document.createElement('small');s.textContent=k;
      const t=document.createElement('strong');t.textContent=v;b.append(s,t);extra.append(b);};
    f2('基准等级',x.basisLevel==null?'未知':x.basisLevel);
    f2('任务布局',x.storyMazeIndexes&&x.storyMazeIndexes.length?x.storyMazeIndexes.join('、'):'无');
    f2('关联主线任务',x.epicQuestIds&&x.epicQuestIds.length?x.epicQuestIds.join('、'):'无');
    f2('世界地图入口',x.worldmapIds&&x.worldmapIds.length?x.worldmapIds.join('、'):'无');
    body.append(extra);
    const meta=nameMeta(id);
    if(meta&&meta.explain){
      const p=document.createElement('p');p.className='muted';p.style.marginTop='4px';
      p.textContent='官方说明：'+meta.explain;body.append(p);
    }
    if(x.evidence&&x.evidence.length){
      const h=document.createElement('h3');h.textContent='分类依据';h.style.fontSize='15px';body.append(h);
      const ul=document.createElement('ul');ul.className='reasons';
      for(const r of x.evidence){const li=document.createElement('li');li.textContent=r;ul.append(li);}
      body.append(ul);
    }
    if(x.mazeClasses&&x.mazeClasses.length){
      const h=document.createElement('h3');h.textContent='布局明细';h.style.fontSize='15px';body.append(h);
      const pre=document.createElement('pre');
      pre.textContent=x.mazeClasses.map(m=>m.index+'：'+catLabel(m.category)+(m.questConnected?'（任务关联）':'')+'；').join('\n');
      body.append(pre);
    }
  }catch(e){note.textContent='读取分类依据失败：'+e.message;}
}
function openImpact(){
  const sel=$('impactRule');sel.replaceChildren(new Option('全部规则',''));
  for(const r of state.rules)sel.append(new Option(r.name,r.id));
  sel.value=impact.rule;
  impact.page=0;renderImpact();$('impactDialog').showModal();
}
function renderImpact(){
  const q=impact.q.trim().toLowerCase(),rule=impact.rule;
  const list=matches.filter(m=>(!rule||m.ruleId===rule)&&(!q||(m.id+' '+pathOf(m.id)+' '+nameOf(m.id)).toLowerCase().includes(q)));
  const pages=Math.max(1,Math.ceil(list.length/PAGE));
  impact.page=Math.max(0,Math.min(impact.page,pages-1));
  const rows=$('impactRows');rows.replaceChildren();
  for(const m of list.slice(impact.page*PAGE,impact.page*PAGE+PAGE)){
    const d=catalog.byId.get(m.id)||{path:'',minLevel:null,category:'unknown'};
    const tr=document.createElement('tr');
    const td1=document.createElement('td');td1.className='pathcell';
    const strong=document.createElement('strong');strong.textContent=nameOf(m.id);td1.append(strong);
    const small=document.createElement('small');small.textContent='副本 '+m.id+' · '+d.path;td1.append(small);
    const td2=document.createElement('td');td2.textContent=d.minLevel==null?'未知':d.minLevel+' 级';
    const td3=document.createElement('td');const badge=document.createElement('span');
    badge.className='badge '+d.category;badge.textContent=catLabel(d.category);td3.append(badge);
    const td4=document.createElement('td');td4.textContent=((ruleById(m.ruleId)||{}).name||'（已删除）')+' · 小怪血量 '+((m.percent??100)/100)+'倍 / 防御 '+((m.defensePercent??100)/100)+'倍 · BOSS 血量 '+((m.bossHpPercent??m.percent??100)/100)+'倍 / 防御 '+((m.bossDefensePercent??m.defensePercent??100)/100)+'倍';
    const td5=document.createElement('td');const info=document.createElement('button');
    info.type='button';info.className='ghost';info.textContent='详情';info.onclick=()=>openDetail(m.id);td5.append(info);
    tr.append(td1,td2,td3,td4,td5);rows.append(tr);
  }
  $('impactEmpty').hidden=list.length>0;
  $('impactCount').textContent=list.length.toLocaleString()+' 个命中 · 第 '+(impact.page+1)+' / '+pages+' 页';
  $('impactPrev').disabled=impact.page===0;$('impactNext').disabled=impact.page>=pages-1;
}

/* ---------- 初始化 ---------- */
async function load(){
  await guard(async()=>{
    try{
      const result=await Promise.all([catalog ? Promise.resolve({dungeons:catalog.list}) : request('/catalog'),request('/state'),request('/names')]);
      const cat=result[0],st=result[1],nm=result[2];
      const warning=$('runtimeWarning');
      if(warning){
        warning.hidden=!st.runtimeConnected||(st.runtime?.capabilities&64)!==0;
        warning.textContent=warning.hidden?'':'当前游戏中的旧版运行模块尚不支持独立血量、防御。配置可以保存，请更新 GM 运行模块并重新启动游戏后使用。';
      }
      const byId=new Map();for(const d of cat.dungeons)byId.set(d.id,d);
      catalog={list:cat.dungeons,byId:byId};
      names=nm.dungeons||{};
      separateStatsSupported=st.separateMonsterStatsSupported===true;usageSupported=st.usageLimitsSupported===true;bossSupported=st.bossHpBarSupported===true;extendedSupported=st.extendedHpOptionsSupported===true;combatSupported=st.combatMultipliersSupported===true;aiSupported=st.monsterAiOptionsSupported===true;aiExtraSupported=st.monsterAiExtraOptionsSupported===true;bossAiSupported=st.bossAiOptionsSupported===true;hitstunSupported=st.hitstunOptionsSupported===true;
      state=st.state;draft=blankDraft();step=1;draftDirty=false;showPicker=false;
      await fetchMatches(state.rules);
      renderSteps();renderStep();renderRules();renderStatus();
    }catch(e){
      $('saveState').textContent='读取失败';
      $('saveState').className='pill warn';
      throw e;
    }
  });
}
$('impactQ').oninput=()=>{impact.q=$('impactQ').value;impact.page=0;renderImpact();};
$('impactRule').onchange=()=>{impact.rule=$('impactRule').value;impact.page=0;renderImpact();};
$('impactPrev').onclick=()=>{impact.page--;renderImpact();};
$('impactNext').onclick=()=>{impact.page++;renderImpact();};
$('reload').onclick=()=>{if(draftDirty&&!confirm('放弃当前未保存的编辑？'))return;load();};
$('help').onclick=()=>$('helpDialog').showModal();
/* ---------- 批量规则文件 ---------- */
let pendingImport=null;
function parseRuleFile(text,catalogVersion){
  const data=JSON.parse(text.replace(/^\uFEFF/,''));
  if(!data||typeof data!=='object'||Array.isArray(data)||!Array.isArray(data.rules)||data.rules.length===0||data.rules.length>32)
    throw Error('文件须包含 1～32 条规则。');
  if(data.format!==undefined&&data.format!=='dnf110us-dungeon-rules')throw Error('不是副本难度规则文件。');
  if(data.schemaVersion!==undefined&&data.schemaVersion!==1)throw Error('规则文件版本不支持。');
  if(data.catalogVersion!==catalogVersion)throw Error('文件的副本目录版本与当前服务端不同，请使用同版本配置。');
  const keys=['name','enabled','mode','minLevel','maxLevel','dungeonIds','excludedIds','percent','maxRows','bossHpBar','smallHpBar','hpMode','rowsMode',...USAGE.flatMap(([key])=>[key+'Mode',key+'Limit']),...FACTORS.flatMap(([key])=>[key+'Mode',key+'Percent'])];
  return data.rules.map(r=>{
    if(!r||typeof r!=='object'||Array.isArray(r))throw Error('规则内容格式错误。');
    const copy={id:crypto.randomUUID()};
    for(const key of keys)if(Object.hasOwn(r,key))copy[key]=r[key];
    for(const [key] of FACTORS)if(copy[key+'Mode']==='custom'&&!supported(key))throw Error('服务端不支持文件中的参数，请先更新服务端。');
    for(const [key] of USAGE)if(copy[key+'Mode']&&copy[key+'Mode']!=='pvf'&&!usageSupported)throw Error('服务端不支持使用次数限制，请先更新服务端。');
    return separateStatsSupported?normalizeBossStats(copy):copy;
  });
}
$('export').onclick=()=>{
  if(!state||busy)return;
  if(!state.rules.length){toast('暂无已保存规则可导出。',true);return;}
  const data={format:'dnf110us-dungeon-rules',schemaVersion:1,catalogVersion:state.catalogVersion,rules:state.rules};
  const blob=new Blob([JSON.stringify(data,null,2)],{type:'application/json'});
  const url=URL.createObjectURL(blob),a=document.createElement('a');
  a.href=url;a.download='dungeon-rules-'+new Date().toISOString().replace(/[:.]/g,'-')+'.json';a.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
  toast('已导出全部 '+state.rules.length+' 条已保存规则。');
};
$('import').onclick=()=>{
  if(!state||busy)return;
  $('importFiles').value='';$('importFiles').click();
};
$('importFiles').onchange=()=>{
  const files=Array.from($('importFiles').files||[]);if(!files.length)return;
  guard(async()=>{
    pendingImport=null;
    if(files.length>32||files.reduce((n,f)=>n+f.size,0)>2*1024*1024)throw Error('最多选择32个文件，总大小不能超过2 MB。');
    const revision=state.revision,catalogVersion=state.catalogVersion,added=[];
    for(const file of files){
      try{added.push(...parseRuleFile(await file.text(),catalogVersion));}
      catch(e){throw Error(file.name+'：'+e.message);}
      if(state.rules.length+added.length>32)throw Error('追加后超过32条规则，请减少导入内容。');
    }
    const rules=[...structuredClone(state.rules),...added];
    // Validate against the server's catalog, numeric limits and all rule fields before offering save.
    await request('/preview','POST',{revision,catalogVersion,rules});
    if(state.revision!==revision)throw Error('规则已变化，请重新选择文件。');
    pendingImport={revision,catalogVersion,rules};
    $('importSummary').textContent='已校验 '+files.length+' 个文件，共 '+added.length+' 条规则（启用 '+added.filter(r=>r.enabled).length+' 条）。追加后共 '+rules.length+' 条。';
    $('importNames').replaceChildren();
    for(const r of added){const li=document.createElement('li');li.textContent=r.name+(r.enabled?' · 启用':' · 停用');$('importNames').append(li);}
    $('importError').textContent='';$('importConfirm').disabled=false;$('importDialog').showModal();
  });
};
$('importConfirm').onclick=()=>guard(async()=>{
  if(!pendingImport)return;
  try{
    if(state.revision!==pendingImport.revision)throw Error('规则已变化，请关闭窗口后重新导入。');
    const res=await request('/state','PUT',pendingImport);
    state=res.state;pendingImport=null;$('importDialog').close();
    renderStatus();renderRules();toast('规则已批量追加导入。');
    await fetchMatches(state.rules);renderRules();if(step===3)renderStep();
  }catch(e){$('importError').textContent=e.message;throw e;}
});
$('importDialog').addEventListener('close',()=>{pendingImport=null;});
panel.querySelectorAll('dialog').forEach(d=>{
  d.addEventListener('click',e=>{if(e.target.closest('[data-close]')||e.target===d)d.close();});
});
window.addEventListener('beforeunload',e=>{if(draftDirty){e.preventDefault();e.returnValue='';}});
let initialized=false;
document.querySelector('[data-tab="dungeon-rules"]').addEventListener('click',()=>{if(!initialized){initialized=true;load();}});

})();
