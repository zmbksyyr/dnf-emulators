
'use strict';
const gmOperations = (() => {
  const labels = {equipment:'装备',material:'材料',card:'卡片',common:'普通',uncommon:'高级',rare:'稀有',unique:'神器',epic:'史诗',chronicle:'异界',legendary:'传说',mythic:'神话',primeval:'太初'};
  let active = '', generation = 0, health = null;
  const e = escapeHtml;
  const $o = s => document.querySelector(s);
  const arr = v => Array.isArray(v) ? v : [];
  function activityPeriodLabel(row) {
    if(row.localSeason) return `街机内部赛季（${row.inLocalSeason?'赛季内':'赛季外'}，不决定活动开关） · ${localWindowLabel(row.localSeason)}`;
    return localWindowLabel(row.localWindow);
  }
  function localWindowLabel(w) {
    if(!w) return '未使用本地活动窗口';
    const stamp=s=>new Date((Number(s)+28800)*1000).toISOString().slice(0,19).replace('T',' ');
    return `原始 ${stamp(w.originalStart)} 至 ${stamp(w.originalEnd)}；本地 ${stamp(w.start)} 至 ${stamp(w.end)}（UTC+8，${w.inclusiveEnd?'含末秒':'不含终点'}） · ${w.policy}`;
  }
  const field = (name,label,content,note='') => `<label class="ops-field">${e(label)}${content.replaceAll('{name}',e(name))}${note ? `<small>${e(note)}</small>` : ''}</label>`;
  const input = (name,label,value='',type='text',extra='',note='') => field(name,label,`<input name="{name}" type="${type}" value="${e(value ?? '')}" ${extra}>`,note);
  const select = (name,label,options,value) => field(name,label,`<select name="{name}">${options.map(([v,l])=>`<option value="${e(v)}" ${String(value)===String(v)?'selected':''}>${e(l)}</option>`).join('')}</select>`);
  const check = (name,label,value) => field(name,label,`<input type="checkbox" name="{name}" ${value?'checked':''}>`);
  const button = (id,text) => `<button type="button" id="${id}">${e(text)}</button>`;
  const bind = (id,fn) => $o('#'+id).addEventListener('click',()=>run(async()=>{ const el=$o('#'+id); el.disabled=true; try { await fn(); } finally { el.disabled=false; } }));
  const val = (form,key) => form.elements.namedItem(key).value;
  const num = (form,key) => Number(val(form,key));
  const ids = text => { const values=text.trim()?text.split(/[,，\s]+/).map(Number):[]; if(values.some(x=>!Number.isInteger(x)||x<0)) throw new Error('ID 必须为非负整数，以逗号或空格分隔'); return [...new Set(values)]; };
  const status = (text,error=false) => { const el=$o('#ops-status'); el.textContent=text; el.classList.toggle('ops-error',error); };
  const request = async (path,method,body) => api(path,{method,headers:{'Content-Type':'application/json',...(health?{'X-GM-Process-Id':String(health.processId)}:{})},body:JSON.stringify(body)});
  const put = (path,body) => request(path,'PUT',body);
  function showTable(target,rows,columns) {
    const el=typeof target==='string'?$o(target):target;
    el.innerHTML=`<div class="ops-scroll"><table><thead><tr>${columns.map(c=>`<th>${e(c[1])}</th>`).join('')}</tr></thead><tbody>${rows.map(r=>`<tr>${columns.map(c=>`<td>${e(typeof c[0]==='function'?c[0](r):r[c[0]])}</td>`).join('')}</tr>`).join('')}</tbody></table></div>`;
    if(!rows.length)el.textContent='暂无记录';
  }
  async function readHealth(){
    health=await api('/tool/health');
    $o('#ops-health').textContent=`进程 ${health.processId} · 认证 ${health.authentication} · 邮件 ${health.onlineMail?'可用':'不可用'} · 数据库已连接`;
    return health;
  }
  async function activities(body,token){
    let view=await api('/activities'); if(token!==generation)return;
    body.innerHTML=`<h3>活动控制</h3><p class="ops-note">依据当前 PVF 目录和地区限制。保存使用当前活动版本，冲突时需重新读取。</p><form id="ops-activity-form"><div class="ops-grid">${input('search','筛选名称、代号或 ID')}${field('id','活动','<select name="{name}" size="6"></select>')}${input('title','显示标题')}${input('startsAt','开始时间','','datetime-local')}${input('endsAt','结束时间','','datetime-local')}${check('calendar','在日历显示',true)}</div><div id="ops-activity-info" class="ops-result"></div><div class="ops-actions">${button('ops-activity-on','开启')}${button('ops-activity-off','关闭')}${button('ops-activity-default','恢复默认')}${button('ops-activity-schedule','设置时间')}${button('ops-activity-display','保存标题与日历')}</div></form>`;
    const form=$o('#ops-activity-form'); let selected;
    function update(){selected=arr(view.activities).find(a=>String(a.id)===val(form,'id'));if(!selected)return;
      form.elements.title.value=selected.title||''; form.elements.calendar.checked=selected.calendar;
      for(const key of ['startsAt','endsAt'])form.elements[key].value=selected[key]?new Date(selected[key]*1000-new Date().getTimezoneOffset()*60000).toISOString().slice(0,16):'';
      $o('#ops-activity-info').textContent=`${selected.name} · ID ${selected.id} · ${selected.region} · ${selected.active?'生效':'未生效'} · 模式 ${selected.mode} · 版本 ${selected.revision} · ${activityPeriodLabel(selected)} · ${selected.hint||selected.path}`;
    }
    function filter(){const q=val(form,'search').toLowerCase();form.elements.id.innerHTML=arr(view.activities).filter(a=>`${a.id} ${a.name} ${a.code}`.toLowerCase().includes(q)).map(a=>`<option value="${a.id}">${e(a.name)} (${a.id} · ${e(a.region)})</option>`).join('');update();}
    form.elements.search.addEventListener('input',filter);form.elements.id.addEventListener('change',update);filter();
    for(const action of ['on','off','default','schedule','display'])bind('ops-activity-'+action,async()=>{
      if(!selected)throw new Error('请选择活动');
      const start=val(form,'startsAt'),end=val(form,'endsAt');
      if(action==='schedule'&&(!start||!end||new Date(start)>=new Date(end)))throw new Error('请填写有效的开始和结束时间');
      await put('/activities',{changes:[{id:selected.id,action:action==='default'?'reset':action,expectedRevision:selected.revision,title:val(form,'title')||null,calendar:form.elements.calendar.checked,startsAt:start?Math.floor(new Date(start).getTime()/1000):null,endsAt:end?Math.floor(new Date(end).getTime()/1000):null}],reason:'本地 GM 控制台操作'});
      const id=selected.id;view=await api('/activities');form.elements.id.value=String(id);update();status('活动配置已保存并重新读取');
    });
  }
  function rateFields(group,value){return `<fieldset><legend>${e(group)}</legend><div class="ops-grid">${Object.entries(labels).map(([key,label])=>input(key,label,value?.[key],'number','min="0" max="100" step="0.0001"','百分比，留空采用 PVF')).join('')}</div></fieldset>`;}
  function readRates(form){const out={}; for(const key of Object.keys(labels)){const v=val(form,key);out[key]=v===''?null:Number(v);if(out[key]!==null&&(!Number.isFinite(out[key])||out[key]<0||out[key]>100))throw new Error('掉率必须为 0 到 100 的百分比');}return out;}
  async function drops(body,token){
    const [rates,catalog,regions]=await Promise.all([api('/drop-rates'),api('/drop-catalog'),api('/drop-regions')]);if(token!==generation)return;
    body.innerHTML=`<h3>掉率与掉落预览</h3><p class="ops-note">所有掉率单位均为百分比。留空沿用 PVF，保存保留其他未编辑配置。先选择类别，再修改数值。</p><div class="ops-grid">${select('group','配置类别',[['defaults','全局掉率'],['traditionalHell','传统深渊'],['normal105','105 普通副本']],'defaults')}</div><form id="ops-rate-form">${rateFields('全局掉率',rates.defaults)}</form><form id="ops-access-form"><h3>单机准入设置</h3><div class="ops-grid">${Object.entries({ignoreDailyEntryLimits:'忽略每日入场限制',ignoreWeeklyEntryLimits:'忽略每周入场限制',ignoreRewardLimits:'忽略奖励次数限制',freeEntryMaterials:'免除入场材料',infiniteFatigue:'无限疲劳'}).map(([k,l])=>check(k,l,rates.access?.[k])).join('')}</div></form><div class="ops-actions">${button('ops-rate-save','保存掉率和准入设置')}</div><h3>目录预览</h3><form id="ops-preview-form"><div class="ops-grid">${input('search','搜索副本或区域')}${field('scope','目录范围','<select name="{name}" size="5"></select>')}${input('difficulty','难度',0,'number','min="0" max="255"')}${input('monster','怪物 ID',0,'number','min="0" max="4294967295"')}${check('includeItems','包含具体物品',true)}</div><div class="ops-actions">${button('ops-preview','预览掉落')}${button('ops-regions','查看区域')}</div></form><div id="ops-preview-result"></div>`;
    const group=$o('#ops-body select[name=group]');group.addEventListener('change',()=>{$o('#ops-rate-form').innerHTML=rateFields(group.selectedOptions[0].textContent,rates[group.value]);});
    bind('ops-rate-save',async()=>{const next=structuredClone(rates);next[group.value]=readRates($o('#ops-rate-form'));for(const el of $o('#ops-access-form').elements)if(el.type==='checkbox')next.access[el.name]=el.checked;const saved=await put('/drop-rates',next);Object.assign(rates,saved);status('掉率和准入设置已保存');});
    const form=$o('#ops-preview-form');const scopes=arr(catalog.scopes||catalog);
    const filter=()=>{const q=val(form,'search');form.elements.scope.innerHTML=scopes.filter(s=>`${s.name} ${s.key} ${arr(s.regions).map(r=>r.name).join(' ')}`.includes(q)).map(s=>`<option value="${e(s.key)}">${e(s.name)} (${e(s.key)})</option>`).join('');};form.elements.search.addEventListener('input',filter);filter();
    bind('ops-preview',async()=>{const s=scopes.find(s=>s.key===val(form,'scope'));if(!s)throw new Error('请选择目录');const result=await request('/drop-preview','POST',{scope:s.key,dungeonId:s.members?.[0]?.dungeonId||0,difficulty:num(form,'difficulty'),monster:num(form,'monster'),mode:1,includeItems:form.elements.includeItems.checked});renderSummary($o('#ops-preview-result'),result);status('掉落预览已读取');});
    bind('ops-regions',()=>{renderSummary($o('#ops-preview-result'),regions);status('区域目录已读取');});
  }
  const multipliers={percent:'生命值',attackPercent:'攻击力',attackSpeedPercent:'攻击速度',moveSpeedPercent:'移动速度',defensePercent:'防御力',attackWaitPercent:'攻击等待',sightPercent:'视野',warlikePercent:'好战性',skillCooldownPercent:'技能冷却',bossAttackWaitPercent:'领主攻击等待',bossSightPercent:'领主视野',bossWarlikePercent:'领主好战性',bossSkillCooldownPercent:'领主技能冷却',hitRecoveryPercent:'硬直恢复',hitResistancePercent:'硬直抗性',hitResistanceIncreaseTimePercent:'硬直抗性增加时间',hitResistanceDecreaseTimePercent:'硬直抗性减少时间',bossHitRecoveryPercent:'领主硬直恢复',bossHitResistancePercent:'领主硬直抗性',bossHitResistanceIncreaseTimePercent:'领主硬直抗性增加时间',bossHitResistanceDecreaseTimePercent:'领主硬直抗性减少时间'};
  const modeKey=k=>k==='percent'?'hpMode':k.replace(/Percent$/,'Mode');
  async function dungeons(body,token){
    const [view,catalog,details]=await Promise.all([api('/dungeon-difficulty/rules/state'),api('/dungeon-difficulty/rules/catalog'),api('/dungeon-difficulty/rules/details')]);if(token!==generation)return;
    const data=structuredClone(view.state);let edit=-1;
    body.innerHTML=`<h3>副本难度规则</h3><p class="ops-note">${e(view.runtimeNote)} 修改后保存整组规则，先列规则优先。列表目录可用于选择副本 ID。</p><div class="ops-actions">${button('ops-rule-add','新增规则')}${button('ops-rule-save','保存规则组')}${button('ops-rule-download','下载策略包')}${button('ops-dungeon-catalog','副本目录')}${button('ops-dungeon-details','详细目录')}</div><div id="ops-rules"></div><div id="ops-rule-editor"></div><div id="ops-dungeon-result"></div>`;
    function list(){showTable('#ops-rules',data.rules,[['name','规则'],[r=>r.enabled?'启用':'停用','状态'],['mode','范围'],[r=>r.dungeonIds.join(', '),'副本 ID'],[r=>r.hpMode==='pvf'?'PVF':r.percent+'%','生命值']]);const box=document.createElement('div');box.className='ops-actions';data.rules.forEach((r,i)=>{const b=document.createElement('button');b.type='button';b.textContent='编辑 '+r.name;b.onclick=()=>editor(i);box.append(b);});$o('#ops-rules').append(box);}
    function editor(i){edit=i;const r=data.rules[i];$o('#ops-rule-editor').innerHTML=`<form id="ops-rule-form" class="ops-rule"><h3>编辑规则</h3><div class="ops-grid">${input('name','名称',r.name)}${check('enabled','启用',r.enabled)}${select('mode','适用范围',[['levels','等级区间'],['selected','指定副本']],r.mode)}${input('minLevel','最低等级',r.minLevel,'number','min="1" max="150"')}${input('maxLevel','最高等级',r.maxLevel,'number','min="1" max="150"')}${input('dungeonIds','副本 ID',r.dungeonIds.join(','))}${input('excludedIds','排除 ID',r.excludedIds.join(','))}${input('maxRows','最大血条数',r.maxRows,'number','min="1" max="100000"')}${select('rowsMode','血条数模式',[['pvf','PVF 默认'],['custom','自定义']],r.rowsMode)}${input('bossHpBar','领主血条显示',r.bossHpBar,'number','min="0" max="255"')}${input('smallHpBar','普通怪血条显示',r.smallHpBar,'number','min="0" max="255"')}</div><details><summary>属性与 AI 百分比</summary><div class="ops-grid">${Object.entries(multipliers).map(([k,l])=>select(modeKey(k),l+'模式',[['pvf','PVF 默认'],['custom','自定义']],r[modeKey(k)]||'pvf')+input(k,l+'百分比',r[k]??100,'number','min="1" max="100000"')).join('')}</div></details><div class="ops-grid">${select('reviveMode','复活额度模式',[['pvf','PVF 默认'],['custom','自定义'],['disabled','禁用']],r.reviveMode)}${input('reviveLimit','复活次数',r.reviveLimit,'number','min="0" max="999"')}${select('potionMode','恢复药额度模式',[['pvf','PVF 默认'],['custom','自定义'],['disabled','禁用']],r.potionMode)}${input('potionLimit','恢复药次数',r.potionLimit,'number','min="0" max="999"')}</div><div class="ops-actions">${button('ops-rule-apply','应用到待保存规则')}${button('ops-rule-remove','删除此规则')}</div></form>`;
      bind('ops-rule-apply',()=>{const f=$o('#ops-rule-form');if(!f.reportValidity())return;const next={...data.rules[edit]};for(const el of f.elements){if(!el.name)continue;next[el.name]=el.type==='checkbox'?el.checked:el.type==='number'?Number(el.value):el.value;}next.dungeonIds=ids(next.dungeonIds);next.excludedIds=ids(next.excludedIds);data.rules[edit]=next;list();status('规则已应用，点击保存规则组写入服务器');});
      bind('ops-rule-remove',()=>{data.rules.splice(edit,1);edit=-1;$o('#ops-rule-editor').innerHTML='';list();});
    }
    list();bind('ops-rule-add',()=>{data.rules.push({id:crypto.randomUUID(),name:'单机规则',enabled:true,mode:'levels',minLevel:1,maxLevel:90,dungeonIds:[],excludedIds:[],percent:100,maxRows:100,bossHpBar:0,smallHpBar:0,hpMode:'pvf',rowsMode:'pvf',reviveMode:'pvf',reviveLimit:3,potionMode:'pvf',potionLimit:5});list();editor(data.rules.length-1);});
    bind('ops-rule-save',async()=>{const saved=await put('/dungeon-difficulty/rules/state',{revision:data.revision,catalogVersion:data.catalogVersion,rules:data.rules});Object.assign(data,saved.state);list();status('副本规则已保存并重新读取');});
    bind('ops-rule-download',async()=>{const response=await fetch('/gm/dungeon-difficulty/rules/policies',{cache:'no-store'});if(!response.ok)throw new Error('策略下载失败 ('+response.status+')');const blob=await response.blob();const url=URL.createObjectURL(blob);const a=document.createElement('a');a.href=url;a.download='cn115-dungeon-policies.bin';a.click();setTimeout(()=>URL.revokeObjectURL(url),1000);status('策略包已下载，共 '+blob.size+' 字节');});
    bind('ops-dungeon-catalog',()=>{renderSummary($o('#ops-dungeon-result'),catalog);status('副本目录已读取');});
    bind('ops-dungeon-details',()=>{renderSummary($o('#ops-dungeon-result'),details);status('副本详细目录已读取');});
  }
  function renderSummary(target,data){
    if (data?.dedicated && ['normal','event'].includes(data.variant) && data.boss && data.defaultCost) {
      const rows=[['副本',`${data.variant==='event'?'活动':'普通'} · ${data.dungeonId}`],['通关首领',data.boss],
        ['默认入场材料',`${data.entryMaterial} × ${data.defaultCost}`],
        ['确定掉落',data.guaranteed?`${data.guaranteed.itemId} × ${data.guaranteed.count}`:'勾选包含物品后查看'],
        ['依据',data.source],['范围',data.specialSource]];
      if(data.group) rows.splice(3,0,['掉落组',data.group]);
      showTable(target,rows.map(([key,value])=>({key,value})),[['key','字段'],['value','内容']]);return;
    }
    const names={id:'ID',name:'名称',path:'PVF 路径',count:'数量',item:'物品 ID',itemId:'物品 ID',rate:'概率',percent:'百分比',dungeonId:'副本 ID',difficulty:'难度',region:'区域',category:'分类',type:'类型',minLevel:'最低等级',maxLevel:'最高等级',key:'键',value:'值'};
    const array=Array.isArray(data)?data:Object.values(data||{}).find(Array.isArray);
    if(array?.length){const rows=array.slice(0,400);const keys=[...new Set(rows.flatMap(x=>x&&typeof x==='object'?Object.keys(x):['value']))].filter(k=>rows.some(x=>typeof x?.[k]!=='object')).slice(0,10);showTable(target,rows.map(x=>x&&typeof x==='object'?x:{value:x}),keys.map(k=>[k,names[k]||k]));if(array.length>400){const note=document.createElement('p');note.textContent=`共 ${array.length} 项，当前显示前 400 项`;target.prepend(note);}return;}
    const entries=Object.entries(data||{});showTable(target,entries.map(([key,value])=>({key:names[key]||key,value:typeof value==='object'?JSON.stringify(value):value})),[['key','字段'],['value','内容']]);
  }
  async function tools(body,token){
    const catalog=await api('/tool/weiyang/catalog');if(token!==generation)return;
    body.innerHTML=`<h3>高级物品邮件</h3><p id="ops-recipient" class="ops-note">收件人使用左侧当前所选角色，发送时再次检查归属。每次操作使用唯一请求编号。</p><form id="ops-stack-form"><div class="ops-grid">${input('itemId','堆叠物品 ID','','number','min="1" max="4294967295" required')}${input('count','数量',1,'number','min="1" max="4294967295" required')}</div><div class="ops-actions">${button('ops-stack-send','发送堆叠邮件')}</div></form><form id="ops-weiyang-form"><h3>未央道具</h3><div class="ops-grid">${select('kind','道具种类',[['compass','司南'],['real','辟邪玉'],['virtual','虚拟辟邪玉']],'compass')}${field('item','道具','<select name="{name}"></select>')}${field('trade','交易状态','<input name="{name}" readonly>')}${input('count','数量',1,'number',`min="1" max="${catalog.maximumCount||999}"`)}</div><div id="ops-weiyang-options" class="ops-grid"></div><div class="ops-actions">${button('ops-weiyang-send','发送未央邮件')}</div></form><details><summary>测试工具</summary><p class="ops-note">需当前账号角色在线且处于支持的副本房间。失败会显示原始原因。</p><form id="ops-room-form"><div class="ops-grid">${select('direction','移动方向',[['up','上'],['down','下'],['left','左'],['right','右']],'right')}</div><div class="ops-actions">${button('ops-room-send','测试房间移动')}</div></form><div id="ops-room-result"></div></details><div id="ops-tool-result" class="ops-result"></div>`;
    function recipient(){if(!state.account||!state.character)throw new Error('请先在左侧选择收件账号和角色');return {accountId:state.account.accountId,characterId:state.character.characterId,requestId:crypto.randomUUID()};}
    bind('ops-stack-send',async()=>{const f=$o('#ops-stack-form');if(!f.reportValidity())return;const r=await request('/tool/stackable-mail','POST',{...recipient(),itemId:num(f,'itemId'),count:num(f,'count')});$o('#ops-tool-result').textContent=r.message||'邮件已发送';status('堆叠邮件已发送');});
    const form=$o('#ops-weiyang-form');let item;
    function optionCount(){return item ? (val(form,'kind')==='compass'?item.optionCount:item.options)||0 : 0;}
    function options(){
      const kind=val(form,'kind');const list=arr(kind==='compass'?catalog.compasses:catalog.odds.filter(x=>x.kind===kind));
      item=list.find(x=>(String(x.item)+':'+(x.trade||''))===val(form,'item'));if(!item)return;
      form.elements.trade.value=kind==='compass'?'':item.trade;
      let out='';
      for(let i=0;i<optionCount();i++){
        const legal=kind==='compass'?new Set(arr(item.groups).flat()):null;
        const choices=arr(kind==='compass'?catalog.compassOptions:catalog.oddOptions).filter(x=>kind==='compass'?legal.has(x.id):x.color===item.colors[i]);
        out+=field('option'+i,'词条 '+(i+1),`<select name="{name}" required>${choices.map(x=>`<option value="${e(x.id)}" ${kind==='compass'&&item.groups[i]?.includes(x.id)?'selected':''}>${e(x.label||x.id)}</option>`).join('')}</select>`);
        if(kind!=='compass')out+=input('value'+i,'词条 '+(i+1)+' 数值',choices[0]?.maximum||0,'number','required');
      }
      if(kind==='compass')out+=field('additional','附加效果（按住 Ctrl 多选）',`<select name="{name}" multiple>${arr(catalog.compassOptions).filter(x=>arr(item.additional).includes(x.id)).map(x=>`<option value="${x.id}">${e(x.label)}</option>`).join('')}</select>`);
      $o('#ops-weiyang-options').innerHTML=out;
      if(kind!=='compass')for(let i=0;i<optionCount();i++){
        const update=()=>{const choice=catalog.oddOptions.find(x=>x.id===num(form,'option'+i)&&x.color===item.colors[i]);if(!choice)return;const value=form.elements.namedItem('value'+i);value.min=choice.minimum;value.max=choice.maximum;value.value=choice.maximum;};
        form.elements.namedItem('option'+i).onchange=update;update();
      }
    }
    function items(){const kind=val(form,'kind');const list=arr(kind==='compass'?catalog.compasses:catalog.odds.filter(x=>x.kind===kind));form.elements.namedItem('item').innerHTML=list.map(x=>`<option value="${x.item}:${e(x.trade||'')}">${e(x.name)} (${x.item} · ${e(x.trade||'司南')})</option>`).join('');options();}
    form.elements.kind.onchange=items;form.elements.namedItem('item').onchange=options;items();
    bind('ops-weiyang-send',async()=>{
      if(!form.reportValidity()||!item)return;
      const kind=val(form,'kind'),opts=[];
      for(let i=0;i<optionCount();i++)opts.push(kind==='compass'?num(form,'option'+i):{id:num(form,'option'+i),value:num(form,'value'+i)});
      const additional=kind==='compass'?Array.from(form.elements.additional.selectedOptions).map(x=>Number(x.value)):null;
      const value={kind,item:Number(item.item),trade:val(form,'trade'),count:num(form,'count'),oddOptions:kind==='compass'?null:opts,compassOptions:kind==='compass'?opts:null,additionalOptions:additional};
      const r=await request('/tool/weiyang-mail','POST',{...recipient(),item:value});$o('#ops-tool-result').textContent=r.message||'未央邮件已发送';status('未央邮件已发送');
    });
    bind('ops-room-send',async()=>{if(!state.account)throw new Error('请先选择账号');const result=await request('/tool/test/room','POST',{account:state.account.accountName,direction:val($o('#ops-room-form'),'direction')});renderSummary($o('#ops-room-result'),result);status(result.success?'房间移动成功':'房间移动未成功，详见返回内容',!result.success);});
  }
  async function customOptions(item,name){
    const data=await api('/tool/equipment/'+encodeURIComponent(item)+'/custom-options');
    let dialog=$o('#ops-custom-dialog');if(!dialog){dialog=document.createElement('dialog');dialog.id='ops-custom-dialog';dialog.className='ops-dialog';document.body.append(dialog);}
    dialog.innerHTML=`<h3>${e(name||item)} 的自定义词条</h3><div class="ops-custom-content"></div><form method="dialog"><button>关闭</button></form>`;renderSummary(dialog.querySelector('.ops-custom-content'),data);dialog.showModal();
  }
  const pages={activities,drops,dungeons,tools};
  $o('#ops-nav').addEventListener('click',ev=>{const b=ev.target.closest('[data-ops]');if(!b)return;run(async()=>{const name=b.dataset.ops;if(active===name&&!$o('#ops-panel').classList.contains('hidden')){$o('#ops-panel').classList.add('hidden');b.classList.remove('active');active='';return;}active=name;const token=++generation;$o('#ops-panel').classList.remove('hidden');document.querySelectorAll('[data-ops]').forEach(x=>x.classList.toggle('active',x===b));status('读取中…');$o('#ops-body').innerHTML='';try{await pages[name]($o('#ops-body'),token);if(token===generation)status('已读取当前配置');}catch(err){status(err.message,true);throw err;}});});
  document.querySelector('#operations').addEventListener('submit',event=>event.preventDefault());
  bind('ops-health-refresh',readHealth);run(readHealth);
  return {customOptions};
})();

