'use strict';
(() => {
  const context=window.DNF110GMContext, byId=id=>document.getElementById(id);
  const make=(tag,cls,text)=>{const el=document.createElement(tag);if(cls)el.className=cls;if(text!==undefined)el.textContent=text;return el;};
  const glyph=(name)=>{const wrap=make('span','arad-glyph');wrap.innerHTML=uiIcon(name);return wrap;};
  const header=document.querySelector('.tool-header'), navigation=document.querySelector('.tool-navigation'), workspace=byId('workspace'), detail=byId('detail');
  const page=byId('tool-page'), originalAside=workspace.querySelector(':scope > aside');
  const pages={overview:['角色总览','overview','管理冒险家的装备、成长与每一份战利品。'],inventory:['背包与装备','inventory','查看完整装备实例、背包与仓库。'],give:['发放装备','items','选择装备、定制词条，通过邮件交付。'],stackables:['发放物品','items','检索材料、消耗品与礼盒。'],quests:['任务管理','quests','查看前置、进度与任务状态。'],mail:['邮件管理','mail','查看附件、投递状态与邮件记录。'],wardrobe:['时装工作室','wardrobe','搭配、试穿、保存草稿与发放装扮。'],'dungeon-rules':['副本难度','dungeons','按副本范围设置规则与例外。'],'drop-rates':['全局掉落','items','管理地面、翻牌与特殊副本掉落规则。'],weiyang:['未央幻境','weiyang','定制司南、辟邪玉与玉荣。'],activities:['活动管理','activities','管理活动开关、时间与日历。'],cubes:['晶体仓库','cubes','管理账号共享晶体与灵魂材料。'],testing:['测试辅助','testing','成长、快捷过图与测试配置。']};
  document.body.classList.add('arad-app');
  document.title='DOF 115 台改 · 角色管理';
  let theme='dark',motion='on';
  try{theme=localStorage.getItem('gm-arad-theme')||theme;motion=localStorage.getItem('gm-arad-motion')||motion;}catch{}
  document.documentElement.dataset.theme=theme;document.documentElement.dataset.motion=motion;
  const sidebar=make('aside','arad-sidebar');sidebar.id='arad-sidebar';sidebar.setAttribute('aria-label','功能导航');
  const brand=make('a','arad-brand');brand.href='#overview';brand.innerHTML='<b>DOF 115 台改</b><span>ARAD CONTROL</span>';brand.onclick=e=>{e.preventDefault();navigation.querySelector('[data-tab=overview]').click();};
  const navSearch=make('input','arad-nav-search');navSearch.type='search';navSearch.placeholder='查找功能';navSearch.setAttribute('aria-label','查找功能');
  sidebar.append(brand,navSearch,navigation);document.body.prepend(sidebar);
  const groups=[['冒险家管理',['overview','inventory','give','stackables','quests','mail','wardrobe']],['阿拉德世界',['dungeon-rules','drop-rates','weiyang','activities','cubes','testing']]];
  const buttons=new Map([...navigation.querySelectorAll('[data-tab]')].map(button=>[button.dataset.tab,button]));
  for(const [title,ids] of groups){
    const label=make('p','arad-nav-label',title);navigation.append(label);
    for(const id of ids){const button=buttons.get(id);if(!button)continue;const info=pages[id];button.replaceChildren(glyph(info[1]),make('span','',info[0]));button.title=info[0];navigation.append(button);}
  }
  const navEmpty=make('p','arad-nav-empty','没有匹配的功能');navEmpty.hidden=true;navigation.append(navEmpty);
  navSearch.oninput=()=>{let visible=0;buttons.forEach(button=>{button.hidden=!button.textContent.includes(navSearch.value.trim());if(!button.hidden)visible++;});navEmpty.hidden=visible>0;navigation.querySelectorAll('.arad-nav-label').forEach(label=>label.hidden=Boolean(navSearch.value));};
  const preferences=make('div','arad-preferences'), themeButton=make('button','','浅色模式'),motionButton=make('button','','界面动效');themeButton.type=motionButton.type='button';
  function appearance(){document.documentElement.dataset.theme=theme;document.documentElement.dataset.motion=motion;themeButton.textContent=theme==='dark'?'切换浅色':'切换深色';themeButton.setAttribute('aria-label',themeButton.textContent+'主题');motionButton.setAttribute('aria-pressed',String(motion==='on'));motionButton.textContent=motion==='on'?'动效 · 开':'动效 · 关';try{localStorage.setItem('gm-arad-theme',theme);localStorage.setItem('gm-arad-motion',motion);}catch{}}
  themeButton.onclick=()=>{theme=theme==='dark'?'light':'dark';appearance();};motionButton.onclick=()=>{motion=motion==='on'?'off':'on';appearance();};preferences.append(themeButton,motionButton);sidebar.append(preferences);appearance();
  const main=make('div','arad-main');document.body.insertBefore(main,header);main.append(header,document.querySelector('.operation-context'),workspace);
  const firstRun=byId('first-run-hint');if(firstRun)main.prepend(firstRun);
  const title=header.querySelector('h1');title.className='arad-breadcrumb';
  const menu=make('button','arad-menu','☰');menu.type='button';menu.setAttribute('aria-label','打开功能导航');menu.setAttribute('aria-controls',sidebar.id);menu.setAttribute('aria-expanded','false');header.prepend(menu);
  const scrim=make('button','arad-scrim');scrim.type='button';scrim.hidden=true;scrim.setAttribute('aria-label','关闭功能导航');document.body.append(scrim);
  function closeNav(){const wasOpen=sidebar.classList.contains('is-open');sidebar.classList.remove('is-open');sidebar.inert=innerWidth<=760;scrim.hidden=true;menu.setAttribute('aria-expanded','false');if(wasOpen)menu.focus();}
  menu.onclick=()=>{sidebar.inert=false;sidebar.classList.add('is-open');scrim.hidden=false;menu.setAttribute('aria-expanded','true');navSearch.focus();};scrim.onclick=closeNav;
  matchMedia('(max-width:760px)').addEventListener('change',closeNav);
  document.addEventListener('keydown',event=>{if(event.key==='Escape'&&sidebar.classList.contains('is-open')){closeNav();menu.focus();}if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='k'){event.preventDefault();if(innerWidth<=760)menu.click();else navSearch.focus();}});
  const heading=make('div','arad-page-heading'),pageTitle=make('h2'),subtitle=make('p');heading.append(pageTitle,subtitle);detail.prepend(heading);
  const selectionDialog=make('dialog','arad-character-dialog');selectionDialog.setAttribute('aria-labelledby','arad-character-title');
  const selectionHead=make('header','arad-dialog-head'),selectionTitle=make('h2','','切换角色');selectionTitle.id='arad-character-title';const selectionClose=make('button','','×');selectionClose.type='button';selectionClose.setAttribute('aria-label','关闭角色选择');selectionClose.onclick=()=>selectionDialog.close();selectionHead.append(selectionTitle,selectionClose);selectionDialog.append(selectionHead,originalAside);document.body.append(selectionDialog);
  const selectButton=make('button','arad-character-open secondary','切换角色');selectButton.type='button';selectButton.onclick=()=>{if(context.getStatus().busy)return;selectionDialog.showModal();byId('search').focus();};byId('tool-character').closest('label').after(selectButton);byId('tool-character').closest('label').classList.add('arad-native-character');
  const empty=make('section','arad-empty');empty.innerHTML='<h2>欢迎来到阿拉德管理局</h2><p>连接服务端并选择角色，开始管理这次冒险。</p>';detail.append(empty);
  const summary=make('section','arad-character-summary');summary.setAttribute('aria-label','当前角色');byId('selected').before(summary);byId('selected').classList.add('arad-legacy-selected');
  const overview=document.querySelector('[data-panel=overview]'),hero=make('section','arad-hero');hero.innerHTML='<div class="arad-hero-kicker">ADVENTURER PROFILE · 冒险家档案</div><div class="arad-hero-identity"><div class="arad-portrait"></div><div><h2></h2><p></p><div class="arad-hero-meta"></div></div></div><span class="arad-hero-watermark">ARAD<small>THE NEXT CHAPTER</small></span>';overview.prepend(hero);
  const metrics=make('div','arad-metrics');hero.after(metrics);
  const valueDialogs=[];
  for(const [id,label,iconName,key] of [['level','角色等级','fame','level'],['gold','角色金币','gold','gold'],['cera','账号点券','cash','cera']]){
    const form=byId(id+'-form'),input=byId(id),dialog=make('dialog','arad-value-dialog');dialog.setAttribute('aria-label','设置'+label);
    const card=make('button','arad-metric');card.type='button';card.dataset.tone=id;card.append(glyph(iconName),make('span','arad-metric-label',label),make('strong','arad-metric-value','—'),make('span','arad-metric-edit','调整数值 ↗'));metrics.append(card);
    const cancel=make('button','secondary','取消');cancel.type='button';const footer=make('div','arad-dialog-actions'),submit=form.querySelector('[type=submit]');footer.append(cancel,submit);form.append(footer);
    const response=make('p','arad-value-response');response.setAttribute('role','status');footer.before(response);
    dialog.append(form);document.body.append(dialog);let initial='',target=null;
    card.onclick=()=>{if(!context.getCharacter()||context.getStatus().busy)return;initial=input.value;target=context.getCharacter()?.id;response.textContent='';dialog.showModal();window.GmNumeric?.enhance(input);input.focus();};
    cancel.onclick=()=>{if(!context.getStatus().busy)dialog.close();};
    dialog.addEventListener('cancel',event=>{if(context.getStatus().busy)event.preventDefault();});
    dialog.addEventListener('close',()=>{if(target===context.getCharacter()?.id)input.value=String(context.getCharacter()?.[key]??initial);});
    valueDialogs.push({dialog,card,input,key,response,id});
  }
  const progressionMetrics=[];
  for(const [label,name,action,key] of [['可用技能点','sp','set-sp','remainingSp'],['技能定制点','custom','set-tp','bonusTp']]){
    const card=make('button','arad-metric');card.type='button';card.dataset.tone=name;card.append(glyph(name),make('span','arad-metric-label',label),make('strong','arad-metric-value','—'),make('span','arad-metric-edit','调整点数 ↗'));card.onclick=()=>window.GmProgression?.open(action);metrics.append(card);progressionMetrics.push({card,key});
  }
  const oldCards=overview.querySelector('.cards');if(oldCards&&!oldCards.children.length)oldCards.remove();
  const quick=make('section','arad-quick-links');const raid=make('button','arad-raid');raid.type='button';raid.innerHTML='<span>EXPLORE ARAD</span><strong>副本与掉落</strong><small>难度配置 · 战利品规则 ↗</small>';raid.onclick=()=>buttons.get('dungeon-rules').click();quick.append(raid);overview.insertBefore(quick,overview.querySelector('.character-danger'));
  const overviewGrid=make('div','arad-overview-grid'),equipped=make('section','arad-equipped'),overviewSide=make('div','arad-overview-side');
  const equippedHead=make('div','arad-equipped-head'),equippedTitle=make('h3','','已穿戴装备'),openBag=make('button','secondary','打开背包 ↗'),equippedItems=make('div','arad-equipped-items'),equippedNote=make('p','hint');
  openBag.type='button';openBag.onclick=()=>buttons.get('inventory').click();equippedHead.append(equippedTitle,openBag);equipped.append(equippedHead,equippedItems,equippedNote);
  const progression=overview.querySelector('.gm-progression');if(progression)overviewSide.append(progression);overviewSide.append(quick);overviewGrid.append(equipped,overviewSide);metrics.after(overviewGrid);
  if(progression){
    progression.querySelector('h3').textContent='角色操作';
    const actions=progression.querySelector('.progression-actions');
    const actionIcons={grow:'fame','complete-quests':'quests','unlock-special-slots':'unlock','set-sp':'sp','set-tp':'custom','add-sp':'sp','add-tp':'custom','black-diamond':'cubes'};
    for(const button of actions.querySelectorAll('button')){
      const label=button.textContent;button.replaceChildren(glyph(actionIcons[button.dataset.progressAction]),make('span','',label));
      button.setAttribute('aria-haspopup','dialog');
    }
    // 仅移动原角色按钮，不碰 v18 的账号删除、毕业面板或确认处理器。
    const danger=[...overview.querySelectorAll('section.character-danger:not([hidden])')].find(el=>el.querySelector('h3')?.textContent.trim()==='删除角色');
    const deleteButton=danger?.querySelector('button.write.danger');
    if(deleteButton){
      deleteButton.replaceChildren(glyph('delete'),make('span','','删除角色'));
      deleteButton.setAttribute('aria-haspopup','dialog');deleteButton.title='选择账号和角色后确认删除';
      actions.append(deleteButton);
      const warning=danger.querySelector('.hint');
      if(warning)document.querySelector('[aria-labelledby="character-delete-title"] .hint')?.before(warning);
      // gm-extra.js 在 DOMContentLoaded 时仍需这个锚点。
      danger.hidden=true;
    }
  }
  // Preserve the native checkbox, its label association and every existing change handler.
  const switchSelector='.drop-access input[type=checkbox],#quick-room-enabled,#wardrobe-xbrz,#wardrobe-job-filter,#wardrobe-permanent-filter';
  for(const input of document.querySelectorAll(switchSelector)){
    const wrapper=make('span','arad-switch'),track=make('span','arad-switch-track');
    track.setAttribute('aria-hidden','true');input.before(wrapper);wrapper.append(input,track);input.setAttribute('role','switch');
    const label=input.closest('label');if(label)label.classList.add('arad-switch-label');
  }
  const basePortraits=['slayerm','fighterf','gunnerm','magef','priestm','gunnerf','thief','fighterm','magem','darkknight','creator','slayerf','knight','demoniclancer','priestf','gunblader'];
  function updatePortrait(portrait,character){
    const job=characterJob(character),classId=Number(character.classId);
    const art=classId===0&&/剑影|夜刀神/.test(job)?'ghostblade':classId===0&&/剑魂|剑圣|剑神/.test(job)?'blade-master':classId===3&&/元素|大魔导师|元素圣灵/.test(job)?'elementalist':classId===16&&/旅人/.test(job)?'traveler':null;
    const base=basePortraits[classId];
    const file=art|| (base?'class-'+base:classId===16?'archer-cover':null);
    if(portrait.dataset.art===String(file))return;
    portrait.dataset.art=String(file);portrait.classList.toggle('is-base-portrait',!art);
    portrait.replaceChildren();
    if(file){
      const image=make('img');image.src=`assets/arad/${file}.png`;image.alt=(art?job:jobNames[classId])+'职业立绘';
      image.onerror=()=>{portrait.replaceChildren(make('span','arad-portrait-fallback',job.slice(0,1)));portrait.title=job;};
      portrait.append(image);
    }else{portrait.append(make('span','arad-portrait-fallback',job.slice(0,1)));portrait.title=job;}
  }
  function updateEquipped(){
    equippedItems.replaceChildren();const owner=context.getCharacter()?.id;
    if(owner==null||inventoryView.owner!==owner||inventoryView.loading){equippedNote.textContent='正在读取角色装备…';return;}
    if(inventoryView.error){equippedNote.textContent=inventoryView.error;return;}
    const worn=inventoryItems().filter(row=>row.category==='worn');
    equippedNote.textContent=worn.length?'悬停查看物品属性 · 点击进入背包详情':'当前没有已穿戴装备。';
    for(const row of worn){const card=make('button','arad-equipped-item'),icon=createItemIcon(row.itemId,row.listType);card.type='button';card.dataset.itemId=row.itemId;icon.tabIndex=-1;card.setAttribute('aria-label',inventoryName(row)+'，查看背包详情');card.append(icon,make('span',`rarity-${row.display?.rarity??0}`,inventoryName(row)));card.onclick=()=>{buttons.get('inventory').click();inventoryView.chosen=inventoryKey(row);renderInventory();};equippedItems.append(card);}
  }
  document.addEventListener('dnf110:inventory-rendered',updateEquipped);
  let progressVersion=0;
  function updateCharacter(){
    const character=context.getCharacter(),status=context.getStatus();empty.hidden=Boolean(character);summary.hidden=page.value==='overview'||!character;selectButton.disabled=status.busy;
    for(const entry of valueDialogs){entry.card.disabled=!character||!status.adminReady||status.busy;entry.card.querySelector('strong').textContent=character?Number(character[entry.key]).toLocaleString('zh-CN'):'—';if(entry.dialog.open&&status.busy)entry.response.textContent='正在等待服务端确认…';}
    progressionMetrics.forEach(entry=>entry.card.disabled=!character||!status.adminReady||status.busy);
    if(!character)return;
    summary.replaceChildren(glyph('overview'),make('strong','',character.name),make('span','',`${characterJob(character)} · Lv.${character.level}`));
    hero.querySelector('h2').textContent=character.name;hero.querySelector('.arad-hero-identity p').textContent=characterJob(character);
    hero.querySelector('.arad-hero-meta').textContent=`Lv. ${character.level}　·　账号 ${character.accountId}　·　${character.online?'角色在线':'角色状态以服务端校验为准'}`;
    updatePortrait(hero.querySelector('.arad-portrait'),character);
  }
  async function updateProgress(){
    const version=++progressVersion,id=context.getCharacter()?.id;progressionMetrics.forEach(entry=>entry.card.querySelector('strong').textContent='—');if(id===undefined)return;
    try{const progress=await context.api(`/api/characters/${id}/progress`);if(version!==progressVersion||context.getCharacter()?.id!==id)return;progressionMetrics.forEach(entry=>entry.card.querySelector('strong').textContent=progress[entry.key]==null?'—':Number(progress[entry.key]).toLocaleString('zh-CN'));}catch{/* Existing status and operation feedback report connectivity. */}
  }
  function updatePage(){
    const id=page.value,info=pages[id]||[buttons.get(id)?.textContent||'管理控制台','overview',''];title.textContent='DOF 115 台改 / 管理控制台 / '+info[0];pageTitle.textContent=info[0];subtitle.textContent=info[2];summary.hidden=id==='overview'||!context.getCharacter();
    buttons.forEach((button,key)=>{if(key===id)button.setAttribute('aria-current','page');else button.removeAttribute('aria-current');});closeNav();
    hideItemTooltip();const panel=document.querySelector(`[data-panel="${id}"]`);if(panel&&document.documentElement.dataset.motion!=='off'&&!matchMedia('(prefers-reduced-motion: reduce)').matches)panel.animate([{opacity:0,transform:'translateY(9px)'},{opacity:1,transform:'translateY(0)'}],{duration:260,easing:'cubic-bezier(.2,.8,.2,1)'});
  }
  navigation.addEventListener('click',event=>{if(event.target.closest('[data-tab]'))queueMicrotask(updatePage);});
  document.addEventListener('dnf110:character-selected',()=>{if(selectionDialog.open)selectionDialog.close();valueDialogs.forEach(entry=>{if(entry.dialog.open&&!context.getStatus().busy)entry.dialog.close();});updateCharacter();updatePage();updateProgress();updateEquipped();});
  document.addEventListener('dnf110:state-changed',updateCharacter);
  document.addEventListener('dnf110:characters-updated',updateCharacter);
  document.addEventListener('dnf110:operation-finished',event=>{
    for(const entry of valueDialogs)if(entry.dialog.open&&event.detail.path.endsWith('/'+entry.id)){entry.response.textContent=event.detail.message;if(event.detail.state==='success')entry.dialog.close();else entry.response.dataset.tone='error';}
  });
  const foot=make('footer','arad-footer','DUNGEON & FIGHTER　/　ARAD CONTROL');main.append(foot);
  updateCharacter();updatePage();updateProgress();updateEquipped();
})();
