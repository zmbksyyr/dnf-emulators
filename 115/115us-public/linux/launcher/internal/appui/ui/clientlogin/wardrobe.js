(function () {
  'use strict';
  const host = window.WardrobeHost, $ = id => document.getElementById(id);
  const parts = { hair:'头发',hat:'帽子',face:'脸部',breast:'胸部',coat:'上衣',waist:'腰部',pants:'下装',shoes:'鞋',skin:'皮肤',weapon:'武器装扮',aurora:'光环' };
  const jobs = ['男鬼剑士','女格斗家','男神枪手','女魔法师','男圣职者','女神枪手','暗夜使者','男格斗家','男魔法师','黑暗武士','缔造者','女鬼剑士','守护者','魔枪士','女圣职者','枪剑士','弓箭手'];
  const state = { epoch:0, initialized:false, initializing:false, ready:false, source:'', config:null, roles:[], role:null, selected:[], lookProfession:null, tab:'local', page:1, listSeq:0, previewSeq:0, balance:0, playing:0, visible:false, busy:false, order:null, identity:'', queue:[], processing:false, covers:new Map() };
  function node(tag,text,cls){const n=document.createElement(tag);if(text!=null)n.textContent=text;if(cls)n.className=cls;return n}
  function message(text,error){$('wdStatus').textContent=text;$('wdStatus').classList.toggle('error',!!error)}
  function roleHints(role){return {preview_profession:[String(role.profession)],preview_grow_type:[String(role.advancement||0)]}}
  function cloud(action,body,query){return host.call('cloud',{action,body,query},110000)}
  function checkRole(){if(!state.role)throw Error('请先在游戏内创建角色，再刷新账号');return state.role}
  function storageKey(){return 'wardrobe-order:'+state.identity}
  function saveOrder(value){state.order=value;try{if(value)localStorage.setItem(storageKey(),JSON.stringify(value));else localStorage.removeItem(storageKey())}catch(e){message('订单已保留在当前窗口；本地存储不可用，请通过订单页核对结果',true)}}
  function stopAnimation(){cancelAnimationFrame(state.playing);state.playing=0}
  function invalidate(){state.epoch++;state.listSeq++;state.previewSeq++;state.initializing=false;clearTimeout(previewTimer);stopAnimation();for(const job of state.queue.splice(0))job.reject(superseded());}
  function superseded(){const e=Error('已由最新操作替换');e.superseded=true;return e}
  function local(method,query,body,low){return new Promise((resolve,reject)=>{
    if(method==='appearance.preview'&&!low){for(const old of state.queue.filter(x=>x.method===method&&!x.low))old.reject(superseded());state.queue=state.queue.filter(x=>x.method!==method||x.low)}
    const job={method,query,body,epoch:state.epoch,resolve,reject,low:!!low};if(low)state.queue.push(job);else{const index=state.queue.findIndex(x=>x.low);if(index<0)state.queue.push(job);else state.queue.splice(index,0,job)}pump()
  })}
  async function pump(){
    if(state.processing)return;state.processing=true;
    try{while(state.queue.length){const job=state.queue.shift();if(job.epoch!==state.epoch){job.reject(Error('操作已取消'));continue}
      state.activeJob=job;
      try{const result=await host.call('local',{method:job.method,query:job.query,body:job.body},job.method==='prepare'?1210000:80000);if(job.epoch!==state.epoch)throw superseded();job.resolve(result)}catch(e){job.reject(e)}finally{state.activeJob=null}
    }}finally{state.processing=false}
  }
  async function act(button,fn){if(button)button.disabled=true;try{await fn()}catch(e){if(!e.superseded)message(e.message,true)}finally{if(button)button.disabled=false}}
  function displayBalance(){ $('wdBalance').textContent='余额 '+state.balance+' 点券';$('wdPrice').textContent='整套 '+state.config.price+' 点券'; }
  async function init(){
    if(!host.loggedIn()){$('wdGate').hidden=false;$('wdBody').hidden=true;return}
    if(state.initializing)return;state.initializing=true;const epoch=state.epoch;
    try{
      $('wdGate').hidden=false;$('wdGate').textContent='正在读取本人角色与工坊规则…';
      const data=await cloud('init');if(epoch!==state.epoch)return;
      state.config=data.config;state.balance=data.balance;state.roles=data.characters||[];state.identity=host.identity();
      try{state.order=JSON.parse(localStorage.getItem(storageKey())||'null')}catch(e){state.order=null}
      const old=state.role?.id;state.role=state.roles.find(r=>r.id===old)||state.roles[0]||null;
      $('wdRole').replaceChildren();for(const r of state.roles){const o=node('option',r.name+' · '+(jobs[r.profession]||'职业 '+r.profession));o.value=r.id;$('wdRole').append(o)}
      if(state.role)$('wdRole').value=state.role.id;
      displayBalance();state.initialized=true;$('wdGate').hidden=true;$('wdBody').hidden=false;
      if(!state.role){message('此账号暂无角色。请在游戏内创建角色后点击“刷新账号与规则”。');return}
      if(state.order)message('有一笔尚未确认的订单，请到“订单”页查询或重试，避免重复购买。');
      // Selecting a recipient loads the cloud showcase once. Local matching,
      // catalog paging and animation changes never issue cloud requests.
      fetchShowcase();await prepare();if(epoch!==state.epoch)return;await loadTab();
    }catch(e){if(epoch===state.epoch){$('wdGate').textContent=e.message;message(e.message,true)}}finally{if(epoch===state.epoch)state.initializing=false}
  }
  async function prepare(){
    checkRole();if(state.ready)return;message('本地：首次准备 PVF / NPK 素材，后续复用缓存；可随时取消。');
    const data=await local('prepare');state.source=data.source;state.ready=true;message('本地素材已就绪。搜索、搭配、预览和分享码处理均在本机完成。');
  }
  let showcase=null,showcaseRole=0;
  async function fetchShowcase(){const role=state.role,epoch=state.epoch;if(!role)return;try{const list=await cloud('showcase',undefined,{profession:[String(role.profession)],page:['1']});if(epoch===state.epoch&&state.role?.id===role.id){showcase=list;showcaseRole=role.id}}catch(e){if(state.tab==='showcase')message(e.message,true)}}
  function syncSelection(){
    const list=$('wdSelected');list.replaceChildren();
    if(!state.selected.length)list.append(node('p','尚未选择时装，点击衣橱单件即可试穿。','wd-muted'));
    for(const item of state.selected){const row=node('div',null,'wd-selected-row');row.append(node('span',(parts[item.part]||item.part)+' · '+item.name));const b=node('button','移除');b.title='移除 '+item.name;b.onclick=()=>{state.selected=state.selected.filter(v=>v.id!==item.id);syncSelection();schedulePreview()};row.append(b);list.append(row)}
    for(const b of $('wdList').querySelectorAll('[data-item]'))b.classList.toggle('selected',state.selected.some(v=>v.id===Number(b.dataset.item)));
    $('wdBuy').textContent='整套 '+(state.config?.price??1000)+' 点券 · 邮件寄送（'+state.selected.length+' 件）';
  }
  async function loadTab(){
    if(!state.initialized||!state.role)return;const seq=++state.listSeq,tab=state.tab;
    $('wdSearch').hidden=tab!=='local';$('wdPage').textContent='第 '+state.page+' 页';$('wdPrev').disabled=state.page<=1;
    for(const b of document.querySelectorAll('[data-wd-tab]'))b.classList.toggle('active',b.dataset.wdTab===tab);
    $('wdListHint').textContent=tab==='local'?'读取本地衣橱…':'读取云端内容…';
    let rows,total;
    if(tab==='local'){
      await prepare();const data=await local('wardrobe.catalog',{...roleHints(state.role),q:[$('wdQuery').value],part:[$('wdPart').value],page:[String(state.page)]},state.config.policy);rows=data.items;total=data.total;
    }else if(tab==='showcase'&&state.page===1&&showcaseRole===state.role.id&&showcase){rows=showcase;total=rows.length}
    else {rows=await cloud(tab,undefined,tab==='showcase'?{profession:[String(state.role.profession)],page:[String(state.page)]}:['mine','favorites'].includes(tab)?{page:[String(state.page)]}:undefined);total=rows.length}
    if(seq!==state.listSeq)return;
    const list=$('wdList');list.replaceChildren();$('wdNext').disabled=tab==='local'?state.page*30>=total:!['showcase','mine','favorites'].includes(tab)||rows.length<24;
    if(tab==='local'){$('wdListHint').textContent='共 '+total+' 件 · 克隆与黑名单已过滤 · 点击单件替换对应部位';for(const item of rows)renderItem(list,item);syncSelection()}
    else if(['showcase','mine','favorites'].includes(tab)){$('wdListHint').textContent=tab==='mine'?'我的分享 '+rows.length+'/10 · 更换搭配请删除后重新发布':tab==='favorites'?'我的收藏 '+rows.length+'/10 · 原分享删除后保留快照':'按当前角色职业推荐 · 按有效收藏排序 · 封面在本机生成';for(const look of rows)renderLook(list,look,seq)}
    else if(tab==='orders'){renderOrders(rows);$('wdListHint').textContent='最近 30 笔订单。超时请重试原订单，不能据超时判定是否扣款。'}
    else if(tab==='rankings'){renderRanks(rows);$('wdListHint').textContent='北京时间每天 06:00 结算 · 同账号每榜最多获奖一次 · 0 收藏不获奖';}
    if(!rows.length)list.append(node('p',tab==='local'?'没有符合条件的时装，试试其他部位或搜索词。':'这里还没有内容。','wd-muted wd-wide'));
  }
  function renderItem(list,item){const b=node('button',null,'wd-item');b.dataset.item=item.id;b.append(node('div',parts[item.part]||item.part,'wd-part'),node('strong',item.name),node('small','#'+item.id));b.title='套装 / 礼包：'+((item.sets||[]).join('、')||'无来源分组');b.onclick=()=>{if(state.lookProfession!=null&&state.lookProfession!==state.role.profession)state.selected=[];state.lookProfession=state.role.profession;state.selected=state.selected.filter(v=>v.part!==item.part);state.selected.push(item);syncSelection();schedulePreview()};list.append(b)}
  function renderLook(list,value,seq){
    const card=node('article',null,'wd-look'),cover=node('div',null,'wd-look-cover');cover.append(node('span','本地预览'));card.append(cover,node('strong',value.title),node('small',(jobs[value.look.profession]||'职业 '+value.look.profession)+' · '+value.votes+' 收藏'));
    if(value.deleted)card.append(node('small','原分享已删除 · 私人快照'));if(value.blocked)card.append(node('small','包含已屏蔽物品，购买时重新校验'));
    const preview=node('button','试穿此搭配','btn');preview.onclick=()=>act(preview,async()=>{await prepare();if(value.look.source!==state.source)throw Error('分享与本地 PVF 版本不同，请更新资源后预览');state.selected=value.look.items.map(v=>({...v}));state.lookProfession=value.look.profession;syncSelection();await previewNow()});card.append(preview);
    if(!value.mine){const fav=node('button',value.favorite?'取消收藏':'收藏','btn');fav.onclick=()=>act(fav,async()=>{await cloud('favorite',{share:value.id,add:!value.favorite});showcase=null;await loadTab();message(value.favorite?'已取消收藏':'已收藏，该作品有效收藏 +1')});card.append(fav)}
    if(value.mine){const del=node('button','删除分享','btn');let confirm=false;del.onclick=()=>act(del,async()=>{if(!confirm){confirm=true;del.textContent='再次点击确认删除';return}await cloud('delete',{share:value.id});showcase=null;await loadTab();message('分享已删除，名额已释放；他人的收藏快照保留。')});card.append(del)}
    list.append(card);
    if(state.ready&&value.look.source===state.source){
      const key=state.source+':'+value.look.profession+':'+value.look.items.map(v=>v.id).join(',');const cached=state.covers.get(key);
      if(cached)paintCover(cover,cached);else local('appearance.preview',{}, {profession:value.look.profession,grow_type:value.look.grow_type||0,items:value.look.items.map(v=>v.id),action:'rest'},true).then(result=>{if(seq!==state.listSeq)return;const still={layers:(result.layers||[]).map(l=>({frames:l.frames?.length?[l.frames[0]]:[]}))};if(state.covers.size>=24)state.covers.delete(state.covers.keys().next().value);state.covers.set(key,still);paintCover(cover,still)}).catch(()=>{if(cover.isConnected)cover.firstChild.textContent='点击试穿查看'})
    }
  }
  function applyFrame(img,f){img.hidden=!f.png||!f.w||!f.h;img.src='data:image/png;base64,'+f.png;img.style.setProperty('--frame-x',(f.x||0)+'px');img.style.setProperty('--frame-y',(f.y||0)+'px');img.style.setProperty('--frame-w',f.w+'px');img.style.setProperty('--frame-h',f.h+'px');img.style.mixBlendMode=/LINEARDODGE/.test(f.effect||'')?'plus-lighter':f.effect==='DARK'?'multiply':'normal';img.style.filter=/MONOCHROME/.test(f.effect||'')?'grayscale(1)':''}
  function paintCover(cover,data){cover.replaceChildren();for(const layer of data.layers||[]){if(!layer.frames?.length)continue;const img=node('img',null,'wd-layer');img.alt='';applyFrame(img,layer.frames[0]);cover.append(img)}}
  function paint(data){
    stopAnimation();$('wdLayers').replaceChildren();$('wdEmpty').hidden=true;
    const tracks=[];for(const layer of data.layers||[]){if(!layer.frames?.length)continue;const img=node('img',null,'wd-layer');img.alt='';$('wdLayers').append(img);const frames=layer.frames.map(f=>({...f,delay:Math.max(1,Number(f.delay)||120)}));tracks.push({img,frames,duration:frames.reduce((s,f)=>s+f.delay,0),start:layer.start_ms||0,cycle:layer.cycle_ms||0,index:-1})}
    const begin=performance.now();function draw(now){for(const t of tracks){let at=(now-begin)%(t.cycle||t.duration)-t.start,index=0;if(at<0||(t.cycle&&at>=t.duration)){t.img.hidden=true;t.index=-1;continue}while(index<t.frames.length-1&&at>=t.frames[index].delay)at-=t.frames[index++].delay;if(t.index!==index){t.index=index;applyFrame(t.img,t.frames[index])}}if(state.visible)state.playing=requestAnimationFrame(draw)}draw(begin);
  }
  let previewTimer;
  function schedulePreview(){clearTimeout(previewTimer);state.previewSeq++;previewTimer=setTimeout(()=>act(null,previewNow),250)}
  async function previewNow(){
    checkRole();const epoch=state.epoch,seq=++state.previewSeq;await prepare();if(epoch!==state.epoch||seq!==state.previewSeq)return;const items=state.selected.map(v=>v.id);message('本地：正在生成试穿动画…');
    const data=await local('appearance.preview',{}, {profession:state.lookProfession??state.role.profession,grow_type:state.role.advancement||0,items,action:$('wdAction').value});if(seq!==state.previewSeq)return;paint(data);message('本地预览完成。当前搭配 '+items.length+' 件，确认寄送时才会扣点券。');
  }
  async function confirmPurchase(text){const dialog=$('wdConfirm');$('wdConfirmText').textContent=text;dialog.returnValue='cancel';return new Promise(resolve=>{dialog.addEventListener('close',()=>resolve(dialog.returnValue==='ok'),{once:true});dialog.showModal()})}
  function purchaseBody(){const role=checkRole();if(!state.selected.length)throw Error('请先选择时装');if(state.lookProfession!==null&&state.lookProfession!==role.profession)throw Error('这套搭配属于其他职业，请选择对应职业的收件角色');return {character:role.id,source:state.source,items:state.selected.map(v=>v.id),price:state.config.price,revision:state.config.revision}}
  async function buy(){
    if(state.busy)return;if(state.order){state.tab='orders';state.page=1;await loadTab();throw Error('请先查询或重试上一笔订单；确认未支付后再创建新订单')}
    state.busy=true;try{
      const epoch=state.epoch;const latest=await cloud('init');if(epoch!==state.epoch)return;state.config=latest.config;state.balance=latest.balance;displayBalance();syncSelection();
      const request=purchaseBody(),role=state.role;
      if(state.balance<request.price)throw Error('点券不足：需要 '+request.price+' 点券，当前余额 '+state.balance+' 点券');
      if(!await confirmPurchase('收件角色：'+role.name+'\n时装件数：'+request.items.length+' 件\n整套价格：'+request.price+' 点券\n当前余额：'+state.balance+' 点券'))return;
      if(epoch!==state.epoch)return;const random=new Uint8Array(16);crypto.getRandomValues(random);request.id=Array.from(random,n=>n.toString(16).padStart(2,'0')).join('');saveOrder(request);
      message('云端：正在提交订单，请勿重复购买；网络中断可重试原订单。');
      const result=await cloud('purchase',request);if(epoch!==state.epoch)return;saveOrder(null);receiptMessage(result);
    }finally{state.busy=false}
  }
  function receiptMessage(data){const result=data.result||data,receipt=result.receipt||{};if(Number.isFinite(result.balance)){state.balance=result.balance;displayBalance()}message('邮件已发送。订单：'+(data.order||receipt.grant||'')+'；扣除 '+result.price+' 点券。请在游戏内领取附件。')}
  function renderOrders(rows){
    const list=$('wdList');
    if(state.order){const card=node('div',null,'wd-order wd-wide');card.append(node('strong','本机待确认订单'),node('p',state.order.id));const retry=node('button','查询并重试原订单','btn');retry.onclick=()=>act(retry,async()=>{const result=await cloud('purchase',state.order);saveOrder(null);receiptMessage(result);await loadTab()});card.append(retry);const clear=node('button','放弃本机重试记录','btn');let confirmed=false;clear.onclick=()=>{if(!confirmed){confirmed=true;clear.textContent='已核对云端订单，再点一次清除';return}saveOrder(null);act(null,loadTab)};card.append(clear,node('p','清除本机记录不会撤销已扣款或已发邮件，请先核对下方云端订单。','wd-muted'));list.append(card)}
    for(const row of rows){const card=node('div',null,'wd-order wd-wide');card.append(node('strong',row.receipt?'已完成':'待确认 / 可重试'),node('p',row.id),node('p',new Date(row.created*1000).toLocaleString()));if(row.receipt){const r=row.receipt.receipt||{};card.append(node('p','整套 '+row.receipt.price+' 点券 · 邮件 '+(r.mail_ids||[]).join(', ')))}else{const retry=node('button','查询并重试','btn');retry.onclick=()=>act(retry,async()=>{const result=await cloud('retry',{id:row.id});if(state.order&&row.id.endsWith(':'+state.order.id))saveOrder(null);receiptMessage(result);await loadTab()});card.append(retry)}list.append(card)}
  }
  function renderRanks(rows){const t=node('table',null,'wd-ranks wd-wide'),head=t.insertRow();for(const name of ['榜单','名次','作品','收藏','奖励'])head.append(node('th',name));for(const r of rows){if(r.board!=='total'&&r.board!=='job:'+state.role.profession)continue;const tr=t.insertRow();for(const val of [r.board==='total'?'总榜':jobs[state.role.profession],r.rank,r.title,r.votes,r.reward+' 点券'])tr.append(node('td',val))}$('wdList').append(t)}
  async function readEquipped(){
    const role=checkRole(),epoch=state.epoch;
    await prepare();if(epoch!==state.epoch)return;
    message('云端：正在读取角色在当前游戏内穿戴的时装…');
    const data=await cloud('equipped',undefined,{character:[String(role.id)]});
    if(epoch!==state.epoch)return;
    if(data.source!==state.source)throw Error('服务器与本地 PVF 版本不一致，请先更新游戏资源');
    if(!data.items?.length)throw Error('角色当前没有可由工坊复现的时装（默认件、克隆或非时装不计入）');
    state.selected=data.items.map(v=>({...v}));state.lookProfession=role.profession;syncSelection();
    const skipped=data.skipped||[];
    if(skipped.length){const names=skipped.slice(0,3).map(v=>(v.name||('#'+v.id))+(v.reason?'：'+v.reason:'')).join('；');message('已载入游戏内穿戴 '+data.items.length+' 件；另有 '+skipped.length+' 件未载入（'+names+(skipped.length>3?' 等':'')+'）。',true)}
    else message('已载入角色在游戏内穿戴的 '+data.items.length+' 件时装。');
    await previewNow();
  }
  $('wdReadEquipped').onclick=()=>act($('wdReadEquipped'),readEquipped);
  $('wdRefresh').onclick=()=>act($('wdRefresh'),init);
  $('wdPrepare').onclick=()=>act($('wdPrepare'),async()=>{invalidate();state.ready=false;await host.call('cancel');await prepare();await loadTab()});
  $('wdCancel').onclick=()=>act(null,async()=>{invalidate();state.ready=false;await host.call('cancel');message('已取消本地处理，搭配保留。点击“准备本地素材”可重试。')});
  $('wdRole').onchange=()=>act(null,async()=>{invalidate();state.initializing=false;state.role=state.roles.find(v=>v.id===Number($('wdRole').value));state.selected=[];state.lookProfession=state.role.profession;state.page=1;showcase=null;syncSelection();fetchShowcase();await loadTab();schedulePreview()});
  $('wdSearchButton').onclick=()=>act(null,async()=>{state.page=1;await loadTab()});$('wdQuery').onkeydown=e=>{if(e.key==='Enter')$('wdSearchButton').click()};$('wdPart').onchange=()=>$('wdSearchButton').click();
  $('wdPrev').onclick=()=>act(null,async()=>{state.page=Math.max(1,state.page-1);await loadTab()});$('wdNext').onclick=()=>act(null,async()=>{state.page++;await loadTab()});
  for(const b of document.querySelectorAll('[data-wd-tab]'))b.onclick=()=>act(b,async()=>{state.tab=b.dataset.wdTab;state.page=1;for(const job of state.queue.filter(x=>x.low))job.reject(Error('取消封面'));state.queue=state.queue.filter(x=>!x.low);await loadTab()});
  $('wdPreview').onclick=()=>act($('wdPreview'),previewNow);$('wdAction').onchange=schedulePreview;$('wdClear').onclick=()=>{state.selected=[];state.lookProfession=state.role?.profession;syncSelection();schedulePreview()};$('wdZoom').oninput=()=>{$('wdStage').style.setProperty('--wd-zoom',$('wdZoom').value)};
  $('wdBuy').onclick=()=>act($('wdBuy'),buy);
  $('wdPublish').onclick=()=>act($('wdPublish'),async()=>{const body=purchaseBody();await cloud('publish',{...body,title:$('wdTitle').value});showcase=null;message('搭配已发布到云端橱窗。每账号最多 10 个分享。');if(state.tab==='mine')await loadTab()});
  $('wdExport').onclick=()=>act($('wdExport'),async()=>{if(!state.selected.length)throw Error('请先选择时装');const data=await local('appearance.share',{}, {ids:state.selected.map(v=>v.id)});$('wdCode').value=data.code;$('wdCode').select();message('分享码已生成，选中文本后复制即可；此操作不访问云端。')});
  $('wdImport').onclick=()=>act($('wdImport'),async()=>{await prepare();const decoded=await local('appearance.share.apply',{}, {code:$('wdCode').value});if(decoded.skipped?.length)throw Error('本地资源缺少分享中的物品，未载入不完整搭配');const data=await local('wardrobe.resolve',roleHints(checkRole()),{ids:decoded.ids,policy:state.config.policy});state.selected=data.items;state.lookProfession=state.role.profession;syncSelection();await previewNow()});
  host.on('wardrobe.progress',p=>{if(state.visible&&p?.message)message('本地：'+p.message)});
  window.addEventListener('wardrobe:auth',()=>{invalidate();state.initialized=false;state.initializing=false;state.ready=false;state.role=null;state.selected=[];state.config=null;state.order=null;state.covers.clear();showcase=null;$('wdLayers').replaceChildren();$('wdList').replaceChildren();$('wdEmpty').hidden=false;$('wdGate').textContent='登录账号后即可使用时装工坊。';$('wdGate').hidden=false;$('wdBody').hidden=true;if($('wdConfirm').open)$('wdConfirm').close();if(state.visible)act(null,init)});
  window.addEventListener('wardrobe:page',e=>{state.visible=e.detail==='wardrobe';if(state.visible&&!state.initialized)act(null,init);if(!state.visible){stopAnimation();for(const job of state.queue.filter(x=>x.low))job.reject(Error('取消封面'));state.queue=state.queue.filter(x=>!x.low)}});
})();
