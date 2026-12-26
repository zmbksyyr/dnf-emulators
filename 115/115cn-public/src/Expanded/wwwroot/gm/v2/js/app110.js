const jobNames=['鬼剑士（男）','格斗家（女）','神枪手（男）','魔法师（女）','圣职者（男）','神枪手（女）','暗夜使者','格斗家（男）','魔法师（男）','黑暗武士','缔造者','鬼剑士（女）','守护者','魔枪士','圣职者（女）','枪剑士','弓箭手','帝国骑士'];
function characterJob(c){return c.professionName||(jobNames[c.classId]??`职业 ${c.classId}`);}
const $=s=>document.querySelector(s);let rows=[],selected=null,running=false,onlineMailReady=false,onlineAdminReady=false,busy=false;
async function api(path,body,timeoutMs) {
  const writing=body!==undefined&&body!==null, controller=new AbortController();
  const operation=writing?window.GmOperationActivity?.begin(path):null;
  const timer=setTimeout(()=>controller.abort(),timeoutMs??(writing?45000:120000));
  if(operation)lock();
  try {
    const options={signal:controller.signal};
    if(writing)Object.assign(options,{method:'POST',headers:{'Content-Type':'application/json','X-GM-Request':'1'},body:JSON.stringify(body)});
    const response=await fetch('/api/'+path,options);
    const data=await response.json();
    if(!response.ok){const error=Error(data.error||'请求未完成，请稍后重试。');error.confirmed=true;error.httpStatus=response.status;throw error;}
    if(operation)window.GmOperationActivity.finish(operation,'success',data.message||'服务端已确认操作完成。');
    return data;
  } catch(error) {
    const unknown=writing&&(!error.confirmed||error.httpStatus>=500||error.httpStatus===408);
    if(unknown)error.message='未能确认操作结果，请先刷新核对，再重试相同操作；不要重复创建新操作。';
    else if(error.name==='AbortError')error.message='读取超时，请稍后刷新重试。';
    else if(!error.confirmed)error.message='连接暂时中断，请检查本地服务后重试。';
    if(operation)window.GmOperationActivity.finish(operation,unknown?'unknown':'error',error.message);
    throw error;
  } finally {clearTimeout(timer);if(operation)lock();}
}
function message(s,tone='success',title,action){if(tone===true)tone='error';if(typeof s==='string'&&s.startsWith('未能确认操作结果')){tone='warning';title='结果未确认';}$('#message').textContent=s;notifyMessage(s,tone,title,action);}
function lock(){
  const waiting=busy||Boolean(window.GmOperationActivity?.pending());
  document.querySelectorAll('.write').forEach(b=>b.disabled=!onlineAdminReady||waiting||!selected);
  document.querySelectorAll('.account-characters button').forEach(b=>b.disabled=waiting);
  window.updateStackableControls?.();window.updateEquipmentControls?.();window.updateMailControls?.();window.updateInventoryControls?.();
  if(waiting)document.querySelectorAll('.write').forEach(b=>b.disabled=true);
  document.dispatchEvent(new Event('dnf110:state-changed'));
}
async function loadCharacterProfessions(snapshot) {
  let next=0;
  await Promise.allSettled(Array.from({length:Math.min(3,snapshot.length)},async()=>{
    while(rows===snapshot && next<snapshot.length){
      const character=snapshot[next++];
      try {
        const progress=await api(`characters/${character.id}/progress`);
        if(rows!==snapshot)return;
        const branch=progress.branches?.find(b=>b.id===progress.growType);
        if(progress.growType>0 && branch?.name && !branch.name.startsWith('<'))character.professionName=branch.name;
      } catch { /* Keep the base job when progression data is unavailable. */ }
    }
  }));
  if(rows===snapshot)list();
}
const collapsedAccounts = new Set();
function list() {
  const query = $('#search').value.trim().toLowerCase();
  const root = $('#characters');
  root.replaceChildren();
  const groups = new Map();
  for (const character of rows) {
    if (!groups.has(character.accountId)) groups.set(character.accountId, []);
    groups.get(character.accountId).push(character);
  }
  for (const [accountId, characters] of groups) {
    const matches = characters.filter(c => `${c.name} ${characterJob(c)} ${accountId}`.toLowerCase().includes(query));
    if (!matches.length) continue;
    const group = document.createElement('li');
    group.className = 'account-group';
    const details = document.createElement('details');
    details.open = Boolean(query) || !collapsedAccounts.has(accountId);
    const summary = document.createElement('summary');
    const title = document.createElement('strong'); title.textContent = `账号 ${accountId}`;
    const count = document.createElement('span'); count.className = 'account-count';
    count.textContent = query ? `${matches.length} / ${characters.length} 个角色` : `${characters.length} 个角色`;
    summary.append(title, count);
    const children = document.createElement('ul');
    children.className = 'account-characters';
    children.setAttribute('aria-label', `账号 ${accountId} 的角色`);
    for (const c of matches) {
      const item = document.createElement('li'), button = document.createElement('button');
      button.type = 'button';
      const name = document.createElement('span'); name.textContent = c.name;
      const level = document.createElement('small'); level.textContent = `${characterJob(c)} · Lv.${c.level}`;
      button.append(name, level);
      button.classList.toggle('active', c.id === selected?.id);
      button.setAttribute('aria-pressed', String(c.id === selected?.id));
      button.onclick = () => select(c);
      item.append(button); children.append(item);
    }
    details.addEventListener('toggle', () => {
      if (!query) details.open ? collapsedAccounts.delete(accountId) : collapsedAccounts.add(accountId);
    });
    details.append(summary, children); group.append(details); root.append(group);
  }
  if (!root.children.length) {
    const empty = document.createElement('li'); empty.className = 'account-empty';
    empty.textContent = rows.length ? '没有匹配的账号或角色' : '暂无角色，请先在游戏中创建。';
    root.append(empty);
  }
  document.dispatchEvent(new Event('dnf110:characters-updated'));
}
async function select(c,fromRefresh=false){
  if(!fromRefresh&&c.id!==selected?.id&&(busy||window.GmOperationActivity?.pending())){
    message('当前操作正在处理，请等待结果后切换角色。','warning');
    document.dispatchEvent(new Event('dnf110:character-selected'));return;
  }
  selected=c;$('#content').hidden=false;$('#selected').textContent=`${c.name} · Lv.${c.level}`;
  $('#level').value=c.level;$('#gold').value=c.gold;$('#cera').value=c.cera;
  list();lock();document.dispatchEvent(new Event('dnf110:character-selected'));
  await Promise.allSettled([loadMail(),loadInventory()]);
}
let refreshSequence=0,statusSequence=0,statusRequest=null,statusApplied=false;
function applyStatus(status){
  const previous=[running,onlineMailReady,onlineAdminReady];
  running=status.serverRunning===true&&status.databaseAvailable===true;
  onlineMailReady=running&&status.onlineMailReady===true;
  onlineAdminReady=running&&status.onlineAdminReady===true;
  const label=$('#status');
  label.textContent=!status.configured?'请选择游戏客户端':!running?'等待连接':onlineMailReady&&onlineAdminReady?'已连接':'部分功能暂不可用';
  label.dataset.state=!running?'offline':onlineMailReady&&onlineAdminReady?'ready':'limited';
  if(!statusApplied||previous[0]!==running||previous[1]!==onlineMailReady||previous[2]!==onlineAdminReady)lock();
  statusApplied=true;
}
function readStatus(){
  if(statusRequest)return statusRequest;
  const sequence=++statusSequence;
  statusRequest=(async()=>{
    try{const status=await api('status',undefined,15000);if(sequence===statusSequence)applyStatus(status);return {status,current:sequence===statusSequence};}
    catch(error){if(sequence===statusSequence)applyStatus({configured:true});throw error;}
    finally{statusRequest=null;}
  })();
  return statusRequest;
}
async function refresh(){
  const sequence=++refreshSequence;$('#refresh').disabled=true;
  try{
    const {status,current}=await readStatus();if(sequence!==refreshSequence||!current)return;
    if(!status.configured){await openSetup();return;}
    const characters=await api('characters');if(sequence!==refreshSequence)return;
    rows=characters;list();loadCharacterProfessions(rows);
    const character=rows.find(x=>x.id===selected?.id)??rows[0];
    if(character)await select(character,true);
    else{selected=null;$('#content').hidden=true;$('#selected').textContent='请选择角色';document.dispatchEvent(new Event('dnf110:character-selected'));}
    lock();
  }catch(error){if(sequence===refreshSequence){onlineAdminReady=false;onlineMailReady=false;lock();message(error.message,'error');}}
  finally{if(sequence===refreshSequence)$('#refresh').disabled=false;}
}
async function pollStatus(){
  const {status}=await readStatus();
  return status.serverRunning?5000:30000;
}
const adminRequests=new Map();
async function manage(action,data){if(busy||!selected||!onlineAdminReady)return;const id=selected.id,{expectedRevision,...intent}=data,key=JSON.stringify([id,action,intent]);if(!adminRequests.has(key))adminRequests.set(key,{revision:expectedRevision??selected.revision,...data,requestId:crypto.randomUUID()});busy=true;lock();try{const result=await api(`characters/${id}/${action}`,adminRequests.get(key));adminRequests.delete(key);message(result.message);await refresh();}catch(e){if(e.confirmed&&e.httpStatus<500&&e.httpStatus!==408)adminRequests.delete(key);message(e.message,'error');}finally{busy=false;lock();}}
async function edit(action,value){return manage(action,{value});}
$('#level-form').onsubmit=e=>{e.preventDefault();edit('level',Number($('#level').value));};$('#cera-form').onsubmit=e=>{e.preventDefault();edit('cera',Number($('#cera').value));};$('#gold-form').onsubmit=e=>{e.preventDefault();edit('gold',Number($('#gold').value));};$('#give').onclick=sendWeaponMail;$('#mail-refresh').onclick=loadMail;$('#refresh').onclick=refresh;$('#search').oninput=list;document.querySelectorAll('[data-tab]').forEach(b=>b.onclick=()=>{document.querySelectorAll('[data-panel]').forEach(p=>p.hidden=p.dataset.panel!==b.dataset.tab);document.querySelectorAll('[data-tab]').forEach(t=>t.classList.toggle('active',t===b));});refresh();GmPolling.create(pollStatus,{interval:5000});

const weaponRequests = new Map();
async function sendWeaponMail() {
  if (busy || !onlineMailReady || !selected) return;
  const recipient={id:selected.id,name:selected.name};const id=recipient.id;
  if (!weaponRequests.has(id)) weaponRequests.set(id, crypto.randomUUID());
  busy = true; lock();
  try {
    const result = await api(`characters/${id}/weapon-mail`, {requestId: weaponRequests.get(id)});
    weaponRequests.delete(id); await afterMailDelivery(recipient,'破旧的佩刀',1);
  } catch (e) { message(e.message,'error'); }
  finally { busy = false; lock(); }
}
