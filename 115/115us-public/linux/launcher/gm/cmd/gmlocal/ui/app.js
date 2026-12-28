/* DFO 115US local GM — UI and remote operation workflow. */
"use strict";
let rpcSeq=0, envSeq=0;
const pending=new Map();
const $=id=>document.getElementById(id);
const esc=s=>String(s==null?"":s).replace(/[&<>"']/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
const fmtNum=n=>Number(n||0).toLocaleString("en-US");
const rarityClass=r=>r<0?"":`r${Math.max(0,Math.min(8,r|0))}`;
const state={config:{},resource:null,filters:null,logged:false,base:"",user:"",account:null,target:null,cart:[],equipment:[],busy:false,loading:false,accountSeq:0,searchSeq:0,detailId:0,search:{q:"",type:"",slot:"",level_min:0,level_max:0,rarity:null,offset:0,limit:60}};
function postJSLog(method,id,params){return window.__dfolRpc(JSON.stringify({id:++envSeq,method:"jslog",params:{msg:`ui|${method}|${id}|${JSON.stringify(params||{})}`}}));}
function rpc(method,params){return new Promise((resolve,reject)=>{
  const id="r"+(++rpcSeq);
  const timer=method==="pickFolder"?null:setTimeout(()=>finish(new Error(`请求超时（${method}）；写入结果须按原流水核对`)),125000);
  function finish(err,result){if(!pending.has(id))return;pending.delete(id);clearTimeout(timer);err?reject(err):resolve(result);}
  pending.set(id,{finish});
  try {Promise.resolve(postJSLog(method,id,params)).then(raw=>{const ack=JSON.parse(raw);if(ack.ok===false)finish(new Error(ack.error||"请求未受理"));}).catch(e=>finish(e));}catch(e){finish(e);}
});}
async function callSync(method,params){try{return JSON.parse(await postJSLog(method,"s"+(++rpcSeq),params));}catch(e){notice(e.message,true);return {ok:false};}}
window.__dfol={dispatch({event,payload}){if(event==="rpc.result"){const p=pending.get(payload.id);if(p)p.finish(payload.error?new Error(payload.error):null,payload.result);}else if(event==="progress"){onProgress(payload);}}};
function notice(text,error=false){const el=$("notice");el.textContent=text;el.className=error?"error":"success";$("loginMsg").textContent=state.logged?"":text;}
function alertMsg(text){notice(text,/失败|错误|异常|无效|请先|需为|为空/.test(text));}
function receiptText(r){return [r?.message||"操作已完成",r?.note,r?.local_warning,r?.grant_id?`流水：${r.grant_id}`:""].filter(Boolean).join("\n");}
function intValue(value,label,min=0,max=4294967295){const n=Number(value);if(String(value).trim()===""||!Number.isSafeInteger(n)||n<min||n>max)throw new Error(`${label}需为 ${min}–${max} 的整数`);return n;}
function selectPanel(panel){document.querySelectorAll(".nav-btn").forEach(b=>b.classList.toggle("active",b.dataset.panel===panel));document.querySelectorAll(".panel").forEach(p=>p.classList.toggle("active",p.id==="panel-"+panel));if(panel==="history")renderPending();}
function targetText(t=state.target){return t?`${t.characterName}（${t.accountName}，账号 ${t.accountId} / 角色 ${t.characterId}）`:"未选择目标角色";}
function updateTarget(){const text=targetText();$("activeTarget").textContent=`当前账号：${state.account?.username||"未查询"} · 目标：${text}`;$("targetName").textContent=text;}
function targetParams(){if(!state.target||state.target.accountId!==state.account?.account_id)throw new Error("请在当前账号下选择有效角色");return {account:state.target.accountId,character:state.target.characterId};}
function accountParams(){if(!state.account)throw new Error("请先查询账号");return {account:state.account.account_id,username:state.account.username};}
async function writing(action){
  if(state.busy||state.loading)return notice("已有操作正在执行，请等待完成。",true);
  state.busy=true;
  const controls=Array.from(document.querySelectorAll("#content button,#content input,#content select,#content textarea,#btnLogout"));
  const saved=controls.map(el=>[el,el.disabled]);controls.forEach(el=>el.disabled=true);
  try{return await action();}catch(e){notice(e.message,true);}finally{state.busy=false;saved.forEach(([el,disabled])=>el.disabled=disabled);renderPending();}
}
function bindChrome(){document.querySelectorAll("[data-drag]").forEach(el=>el.addEventListener("mousedown",e=>{if(e.button===0&&!e.target.closest("button,input,select,textarea"))callSync("windowDrag");}));$("btnMin").onclick=()=>callSync("windowMinimize");$("btnMax").onclick=()=>callSync("windowToggleMaximize");$("btnClose").onclick=()=>{if(!state.busy||confirm("操作仍可能在服务器完成。关闭后请按原流水核对，确定关闭？"))callSync("windowClose");};}
function fillConfig(){const c=state.config;$("loginAddr").value=c.server_addr||"";$("loginPort").value=c.port||"5051";$("loginUser").value=c.username||"admin";$("loginPass").value=c.password||"";$("loginRemember").checked=!!c.remember_password;$("clientDir").value=c.client_dir||"";$("setClientDir").value=c.client_dir||"";}
async function browse(input){
  if(state.busy)return;
  state.busy=true;
  const controls=[$("btnBrowse"),$("btnSetBrowse"),$("btnLogin")];
  const saved=controls.map(el=>[el,el.disabled]);controls.forEach(el=>el.disabled=true);
  notice("正在打开目录选择窗口…");
  try{
    const r=await rpc("pickFolder");
    if(r.cancelled){notice("已取消选择，原目录保持不变。");return;}
    if(!r.ok||!r.dir)throw new Error(r.error||"未返回有效目录");
    $(input).value=r.dir;
    notice(input==="clientDir"?"目录已选择，点击连接服务器后准备资源。":"目录已选择，请点击应用保存。");
  }catch(e){notice("选择目录失败："+e.message+"；也可直接在目录框粘贴完整路径。",true);}
  finally{state.busy=false;saved.forEach(([el,disabled])=>el.disabled=disabled);}
}
function bindLogin(){
  $("btnBrowse").onclick=()=>browse("clientDir");
  $("btnLogin").onclick=async()=>{
    if(state.busy)return;state.busy=true;$("btnLogin").disabled=true;$("loginMsg").textContent="正在连接…";
    try{
      const addr=$("loginAddr").value.trim(), port=$("loginPort").value.trim(), username=$("loginUser").value.trim(), password=$("loginPass").value;
      if(!addr||!username||!password)throw new Error("请填写服务器地址、账号和授权密码");
      const dir=$("clientDir").value.trim();
      if(dir&&dir!==state.config.client_dir){const r=await rpc("setClientDir",{dir});state.config.client_dir=dir;applyResource(r.resource);}
      const r=await rpc("login",{addr,port,username,password,remember:$("loginRemember").checked});
      $("loginPass").value="";
      location.href="full/index.html#gm";
    }catch(e){$("loginMsg").textContent=e.message;}finally{state.busy=false;$("btnLogin").disabled=false;}
  };
  $("loginPass").addEventListener("keydown",e=>{if(e.key==="Enter")$("btnLogin").click();});
}
let resourcePoll=0, resourceRefresh=false;
function applyResource(res){if(!res)return;state.resource=res;$("chipRes").textContent=res.state==="ready"?`资源 ${res.count} 件`:res.state==="preparing"?"资源准备中…":"资源未就绪";$("chipRes").className="chip "+(res.state==="ready"?"ok":res.state==="failed"?"err":"warn");$("resStatus").textContent=res.text||"";$("setResInfo").textContent=res.text||"";$("resProgressWrap").classList.toggle("hidden",res.state!=="preparing");$("resProgressFill").style.width=`${Math.round((res.progress||0)*100)}%`;}
async function refreshResource(){if(resourceRefresh||state.busy&&state.logged)return;resourceRefresh=true;try{const before=state.resource;const res=await rpc("resourceStatus");applyResource(res);if(res.state==="ready"&&(!state.filters||before?.state!=="ready"||before?.checksum!==res.checksum)){await loadFilters();}if(res.state==="failed")notice(res.error||res.text,true);}catch(e){notice(e.message,true);}finally{resourceRefresh=false;}}
function onProgress(p){if(!p)return;$("resProgressText").textContent=p.label||"";$("resProgressFill").style.width=`${Math.round((p.done||0)/Math.max(1,p.total||1)*100)}%`;if(p.stage==="ready"||p.stage==="error")refreshResource();}
async function findAccount(){
  if(state.busy)return;
  const name=$("accSearch").value.trim();if(!name)return;
  const generation=++state.accountSeq;state.loading=true;state.account=null;state.target=null;updateTarget();$("accInfo").classList.add("hidden");$("accOps").classList.add("hidden");
  try{const acc=await rpc("accountFind",{username:name});const data=await rpc("characters",{account_id:acc.account_id});if(generation!==state.accountSeq)return;state.account=acc;$("accInfo").classList.remove("hidden");$("accOps").classList.remove("hidden");$("accName").textContent=acc.username;$("accId").textContent=acc.account_id;$("accCera").textContent=fmtNum(data.cera);renderCharacters(data.characters||[],acc);updateTarget();}catch(e){if(generation===state.accountSeq)notice(e.message,true);}finally{if(generation===state.accountSeq)state.loading=false;}
}
function renderCharacters(chars,acc){const body=$("charRows");body.innerHTML="";for(const c of chars){const row=document.createElement("tr");row.innerHTML=`<td>${esc(c.name)}</td><td>${esc(c.class_name)}</td><td>${c.level}</td><td>${fmtNum(c.gold)}</td><td>${c.deleted?"已删除":"正常"}</td><td class="ops"></td>`;const add=(text,fn)=>{const b=document.createElement("button");b.textContent=text;b.className="btn small ghost";b.disabled=c.deleted||!c.character_id;b.onclick=fn;row.querySelector(".ops").appendChild(b);};
  add("选为目标",()=>{if(state.busy)return;state.target={accountId:acc.account_id,accountName:acc.username,characterId:c.character_id,characterName:c.name};updateTarget();notice("已选定："+targetText());});
  for(const [label,key,method,max] of [["改等级","level","setLevel",115],["设置金币","gold","setGold",4294967295]])add(label,()=>writing(async()=>{const raw=prompt(`${c.name}：${label}${key==="level"?"（仅改数值，不补成长属性；重登生效）":"（目标总额；重登核对）"}`,String(c[key]));if(raw===null)return;const value=intValue(raw,label,key==="level"?1:0,max);if(!confirm(`确认修改 ${c.name}（角色 ${c.character_id}）的${label}为 ${value}？`))return;const r=await rpc(method,{account:acc.account_id,character:c.character_id,[key]:value});notice(receiptText(r));c[key]=value;row.cells[key==="level"?2:3].textContent=fmtNum(value);}));body.appendChild(row);
}if(!chars.length)body.innerHTML='<tr><td colspan="6">此账号没有角色，可执行账号级操作。</td></tr>';}
function bindAccount(){
  $("btnAccFind").onclick=findAccount;$("accSearch").addEventListener("keydown",e=>{if(e.key==="Enter")findAccount();});
  $("btnGrantCera").onclick=()=>writing(async()=>{const p=accountParams();const n=intValue($("ceraAmount").value,"点券数量",-1e9,1e9);if(!n)throw new Error("数量不能为零");if(!confirm(`对账号 ${p.username} ${n>0?"增加":"扣除"} ${Math.abs(n)} 点券？`))return;const r=await rpc("grantCera",{...p,amount:n,reason:$("ceraReason").value});notice(receiptText(r));if(r.balance!=null)$("accCera").textContent=fmtNum(r.balance);});
  $("btnChangePass").onclick=()=>writing(async()=>{const p=accountParams(),pw=$("newPassword").value;if(pw.length<6)throw new Error("新密码至少 6 位");if(!confirm(`确认重置账号 ${p.username} 的密码？`))return;const r=await rpc("changePassword",{...p,new_password:pw});$("newPassword").value="";notice(receiptText(r));});
  $("btnRename").onclick=()=>writing(async()=>{const p=accountParams(),name=$("newUsername").value.trim();if(!/^\w{3,20}$/.test(name))throw new Error("账号名需为 3–20 位字母、数字或下划线");if(!confirm(`确认将 ${p.username} 改名为 ${name}？`))return;const r=await rpc("renameAccount",{...p,new_username:name});state.account=null;state.target=null;updateTarget();$("accInfo").classList.add("hidden");$("accOps").classList.add("hidden");$("accSearch").value=name;notice(receiptText(r)+"\n请重新查询新账号，原同名子 GM 授权不会自动改名。");});
}

function bindItems() {
  $("btnItemSearch").onclick = () => doSearch(0);
  $("btnItemReset").onclick = () => {
    $("itemQ").value = ""; $("itemType").value = ""; $("itemSlot").value = "";
    $("itemLevel").value = ""; $("itemRarity").value = "";
    doSearch(0);
  };
  $("itemQ").addEventListener("keydown", (e) => { if (e.key === "Enter") doSearch(0); });
  $("pgPrev").onclick = () => doSearch(Math.max(0, state.search.offset - state.search.limit));
  $("pgNext").onclick = () => doSearch(state.search.offset + state.search.limit);
  $("itemList").addEventListener("click", (e) => {
    const row = e.target.closest(".item-row");
    if (row && row.dataset.id) showDetail(Number(row.dataset.id));
  });
}

async function loadFilters() {
  try {
    const f = await rpc("filters");
    state.filters = f;
    const type = $("itemType"), slot = $("itemSlot"), level = $("itemLevel"), rar = $("itemRarity");
    type.innerHTML = '<option value="">全部分类</option>';
    for (const t of f.types || []) type.insertAdjacentHTML("beforeend", `<option value="${esc(t.key)}">${esc(t.label)} (${t.count})</option>`);
    slot.innerHTML = '<option value="">全部部位</option>';
    for (const s of f.slots || []) slot.insertAdjacentHTML("beforeend", `<option value="${esc(s.key)}">${esc(s.label)} (${s.count})</option>`);
    level.innerHTML = '<option value="">全部等级</option>';
    for (const b of f.level_bands || []) level.insertAdjacentHTML("beforeend", `<option value="${b.min}|${b.max}">${esc(b.label)}</option>`);
    rar.innerHTML = '<option value="">全部品级</option>';
    for (const r of f.rarities || []) rar.insertAdjacentHTML("beforeend", `<option value="${esc(r.key)}">${esc(r.label)} (${r.count})</option>`);
    doSearch(0);
  } catch (e) {
    console.error("filters失败", e);
  }
}

async function doSearch(offset) {
  const f = state.resource && state.resource.state === "ready" && state.filters;
  if (!f) { $("itemList").innerHTML = '<div class="hint" style="padding:16px">本地资源尚未就绪，请先在下方选择客户端目录。</div>'; return; }
  state.search.q = $("itemQ").value.trim();
  state.search.type = $("itemType").value;
  state.search.slot = $("itemSlot").value;
  const lv = $("itemLevel").value;
  if (lv) { const [a, b] = lv.split("|"); state.search.level_min = Number(a) || 0; state.search.level_max = Number(b) || 0; }
  else { state.search.level_min = 0; state.search.level_max = 0; }
  const rv = $("itemRarity").value;
  state.search.rarity = rv === "" ? null : Number(rv);
  state.search.offset = offset || 0;
  try {
    const query = ++state.searchSeq;
    const res = await rpc("search", { ...state.search });
    if(query === state.searchSeq) renderItems(res);
  } catch (e) {
    $("itemList").innerHTML = `<div class="hint" style="padding:16px">搜索失败：${esc(e.message)}</div>`;
  }
}

function renderItems(res) {
  const list = $("itemList");
  list.innerHTML = "";
  if (!res.items || !res.items.length) {
    list.innerHTML = '<div class="hint" style="padding:16px">没有匹配的物品。</div>';
    $("pgInfo").textContent = "0 条";
    $("pgPrev").disabled = state.search.offset === 0;
    $("pgNext").disabled = true;
    return;
  }
  const frag = document.createDocumentFragment();
  for (const it of res.items) {
    const div = document.createElement("div");
    div.className = "item-row" + (it.i === state.detailId ? " selected" : "");
    div.dataset.id = it.i;
    const sub = [];
    if (it.tl) sub.push(esc(it.tl));
    if (it.k === "equipment" && it.lv) sub.push("Lv." + it.lv);
    if (it.hr) sub.push(`<span class="${rarityClass(it.r)}">${esc(rarityLabel(it.r))}</span>`);
    if (it.sl) sub.push("上限" + it.sl);
    sub.push("ID " + it.i);
    div.innerHTML = `
      <div class="item-icon" data-icon="${it.i}"></div>
      <div class="item-meta">
        <div class="item-name ${rarityClass(it.hr ? it.r : -1) === "r-1" ? "" : rarityClass(it.r)}">${esc(it.n)}</div>
        <div class="item-sub">${sub.join(" · ")}</div>
      </div>`;
    frag.appendChild(div);
  }
  list.appendChild(frag);
  $("pgInfo").textContent = `${state.search.offset + 1}–${state.search.offset + res.items.length} / ${res.total} 条`;
  $("pgPrev").disabled = state.search.offset === 0;
  $("pgNext").disabled = state.search.offset + state.search.limit >= res.total;
  loadIcons(res.items.map((x) => x.i));
}

function rarityLabel(r) {
  const f = state.filters;
  if (f) { const row = (f.rarities || []).find((x) => Number(x.key) === r); if (row) return row.label; }
  return ["普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话", "太初"][r] || String(r);
}

async function loadIcons(ids) {
  try {
    const icons = await rpc("icons", { ids });
    for (const [id, b64] of Object.entries(icons || {})) {
      document.querySelectorAll(`.item-icon[data-icon="${id}"]`).forEach((el) => {
        el.style.backgroundImage = `url(data:image/png;base64,${b64})`;
      });
    }
  } catch (e) { console.error("icons失败", e); }
}

async function showDetail(id) {
  state.detailId = id;
  document.querySelectorAll(".item-row").forEach((el) => el.classList.toggle("selected", Number(el.dataset.id) === id));
  try {
    const d = await rpc("itemDetail", { id });
    if (state.detailId !== id) return;
    const el = $("itemDetail");
    el.classList.remove("hidden");
    const lines = [];
    if (d.type_label) lines.push("类型：" + esc(d.type_label));
    if (d.level) lines.push("等级要求：Lv." + d.level);
    if (d.has_rarity) lines.push(`品级：<span class="${rarityClass(d.rarity)}">${esc(d.rarity_label || rarityLabel(d.rarity))}</span>`);
    if (d.stack_limit) lines.push("堆叠上限：" + d.stack_limit);
    if (d.jobs && d.jobs.length) lines.push("可用职业：" + d.jobs.map(esc).join(" / "));
    lines.push("物品 ID：" + d.id);
    el.innerHTML = `
      <h3 class="${rarityClass(d.has_rarity ? d.rarity : -1) === "r-1" ? "" : rarityClass(d.rarity)}">${esc(d.name)}</h3>
      <div class="dt-line">${lines.join("<br>")}</div>
      ${d.explain ? `<div class="dt-explain">${esc(d.explain)}</div>` : ""}
      ${d.detail ? `<div class="dt-explain">${esc(d.detail)}</div>` : ""}
      ${d.flavor ? `<div class="dt-explain" style="color:#6f7d90">${esc(d.flavor)}</div>` : ""}
      <div class="dt-actions">
        <button class="btn primary" id="btnAddCart">加入发放清单</button>
        ${d.kind === "equipment" ? '<button class="btn primary" id="btnAddEquipment">加入装备打造</button>' : ""}
        <button class="btn ghost" id="btnSendVault">直接发放到仓库</button>
      </div>`;
    $("btnAddCart").onclick = () => addToCart(d);
    if ($("btnAddEquipment")) $("btnAddEquipment").onclick = () => addEquipment(d);
    $("btnSendVault").onclick = () => sendVault(d);
  } catch (e) {
    alertMsg("详情加载失败: " + e.message);
  }
}



function addToCart(d){if(state.busy)return;const it=state.cart.find(x=>x.id===d.id);if(it)it.amount++;else state.cart.push({id:d.id,name:d.name,amount:1,kind:d.kind});renderCart();notice(`已加入发放清单：${d.name}`);}
function renderCart(){const list=$("cartList");list.innerHTML="";$("cartCount").textContent=`（${state.cart.length} 种）`;$("cartBadge").textContent=state.cart.length;$("cartBadge").classList.toggle("hidden",!state.cart.length);for(const [i,it] of state.cart.entries()){const row=document.createElement("div");row.className="cart-item";row.innerHTML=`<span class="grow">${esc(it.name)} · ${it.id}</span><input type="number" min="1" max="4294967295" value="${it.amount}"><button class="btn ghost">移除</button>`;row.querySelector("input").onchange=e=>{try{it.amount=intValue(e.target.value,"数量",1);}catch(err){notice(err.message,true);e.target.value=it.amount;}};row.querySelector("button").onclick=()=>{if(!state.busy){state.cart.splice(i,1);renderCart();}};list.appendChild(row);}if(!state.cart.length)list.textContent="在物品详情中加入清单；也可不选物品仅追加金币或点券。";}
function operationKey(){return `gmlocal-operations:${state.base}:${state.user}`;}
function pendingOperations(){try{return JSON.parse(localStorage.getItem(operationKey())||"[]");}catch(e){throw new Error("本地待核对流水无法读取，请保留数据后处理");}}
function savePending(rows){localStorage.setItem(operationKey(),JSON.stringify(rows));}
async function submitGrant(method,body,description){
  if(pendingOperations().length)throw new Error("存在结果待核对的发放，请先在发放记录页按原流水处理，再创建新发放。");
  const {id}=await rpc("newOperationID");const request={...body,id};
  const entry={method,body:request,description,created:new Date().toISOString()};
  savePending([entry]);return await executePending(entry);
}
async function executePending(entry){const r=await rpc(entry.method,entry.body);savePending(pendingOperations().filter(x=>x.body.id!==entry.body.id));notice(receiptText(r));return r;}
function renderPending(){const el=$("pendingRows");if(!state.logged){el.textContent="请先登录。";return;}let rows;try{rows=pendingOperations();if(!Array.isArray(rows))throw new Error("本地流水格式无效，请保留数据后处理");}catch(e){el.textContent=e.message;return;}el.innerHTML="";for(const entry of rows){const row=document.createElement("div");row.className="history-row";row.innerHTML=`<b>${esc(entry.description)}</b><div>${esc(entry.created)} · ${esc(entry.body.id)}</div><div>账号 ${esc(entry.body.account)} / 角色 ${esc(entry.body.character)}</div><button class="btn primary">按原流水重试/核对</button>`;row.querySelector("button").onclick=()=>writing(async()=>{if(!confirm(`按原目标和原流水重试：${entry.description}？`))return;await executePending(entry);state.cart=[];state.equipment=[];renderCart();renderEquipment();});
const close=document.createElement("button");close.className="btn ghost";close.textContent="已核对，归档此流水";
close.onclick=()=>{if(state.busy)return;if(!confirm("请先按流水号查询服务端发放记录，并核对角色。归档不会撤销服务器已执行的发放，也不会重新发奖。确认已完成核对？"))return;try{const key=operationKey()+":closed";const archived=JSON.parse(localStorage.getItem(key)||"[]");archived.push({...entry,closed:new Date().toISOString()});localStorage.setItem(key,JSON.stringify(archived));savePending(pendingOperations().filter(x=>x.body.id!==entry.body.id));renderPending();notice("流水已在本地归档，原请求和服务端记录仍保留。");}catch(e){notice(e.message,true);}};row.appendChild(close);
el.appendChild(row);}if(!rows.length)el.textContent="没有结果待核对的发放。";}
function bindMail(){
  $("btnClearCart").onclick=()=>{if(!state.busy){state.cart=[];renderCart();}};
  $("btnSendMail").onclick=()=>writing(async()=>{const target=targetParams();const delivery=$("grantDelivery").value;const gold=intValue($("grantGold").value,"金币"),cera=intValue($("grantCera").value,"点券");if(delivery==="mail"&&(gold||cera))throw new Error("游戏邮件仅发送物品；追加金币或点券请选择直接入背包。");if(!state.cart.length&&!gold&&!cera)throw new Error("没有可发放内容");if(state.cart.length>100)throw new Error("单批最多 100 种物品");const body={...target,delivery,gold,cera,reason:$("grantReason").value.trim()||"本地 GM 发放",items:state.cart.map(it=>({template:it.id,amount:intValue(it.amount,"数量",1)}))};const desc=`${targetText()}：${delivery==="mail"?"游戏邮件":"背包"} ${body.items.length} 种物品，金币 +${gold}，点券 +${cera}`;if(!confirm(desc+"\n确认发放？"))return;const r=await submitGrant("grant",body,desc);state.cart=[];renderCart();$("grantGold").value=0;$("grantCera").value=0;$("mailLog").classList.remove("hidden");$("mailLog").textContent=receiptText(r);});
}
async function sendVault(d){return writing(async()=>{const target=targetParams();const raw=prompt(`向 ${targetText()} 的个人仓库发放 ${d.name}，数量：`,"1");if(raw===null)return;const amount=intValue(raw,"数量",1);if(!confirm(`确认给 ${targetText()} 的个人仓库发放 ${d.name} × ${amount}？此接口没有流水去重，网络中断须先核对仓库。`))return;try{const r=await rpc("vaultSend",{...target,template:d.id,amount});notice(receiptText(r));}catch(e){throw new Error(e.message+"\n仓库结果可能已保存，请先核对仓库，不要直接重复发放。");}});}
function addEquipment(d){if(state.busy)return;if(state.equipment.length>=100)return notice("单批最多 100 件装备",true);state.equipment.push({template:d.id,name:d.name,instance_mode:"reinforce",level:0,amplify_type:3,refine:""});renderEquipment();notice(`已加入装备打造：${d.name}`);}
function renderEquipment(){const el=$("equipmentRows");el.innerHTML="";for(const [i,it] of state.equipment.entries()){const tr=document.createElement("tr");tr.innerHTML=`<td>${esc(it.name)}<br>${it.template}</td><td><select data-key="instance_mode"><option value="reinforce">强化</option><option value="amplify">增幅</option><option value="refine">纯锻造</option></select></td><td><input data-key="level" type="number" min="0" max="31"></td><td><select data-key="amplify_type"><option value="1">体力</option><option value="2">精神</option><option value="3">力量</option><option value="4">智力</option></select></td><td><input data-key="refine" type="number" min="0" max="255" placeholder="可空"></td><td><button class="btn ghost">移除</button></td>`;tr.querySelectorAll("[data-key]").forEach(control=>{control.value=it[control.dataset.key];control.onchange=()=>{it[control.dataset.key]=control.value;};});tr.querySelector("button").onclick=()=>{if(!state.busy){state.equipment.splice(i,1);renderEquipment();}};el.appendChild(tr);}if(!state.equipment.length)el.innerHTML='<tr><td colspan="6">在物品详情中选择装备加入打造。</td></tr>';}
function bindEquipment(){
 $("btnEquipmentClear").onclick=()=>{if(!state.busy){state.equipment=[];renderEquipment();}};
 $("btnEquipmentSend").onclick=()=>writing(async()=>{const target=targetParams();if(!state.equipment.length)throw new Error("装备清单为空");const items=state.equipment.map(it=>{const row={template:it.template,instance_mode:it.instance_mode,level:intValue(it.level,"打造等级",0,31)};if(it.instance_mode==="amplify")row.amplify_type=intValue(it.amplify_type,"增幅属性",1,4);if(it.refine!==""){if(it.instance_mode==="refine")throw new Error("纯锻造请在等级栏填写，附加锻造留空");row.refine_level=intValue(it.refine,"附加锻造",0,255);}return row;});const desc=`${targetText()}：打造 ${items.length} 件装备`;if(!confirm(desc+"\n确认按清单参数直接发入背包？"))return;const body={...target,reason:$("equipmentReason").value.trim()||"本地 GM 装备打造"};if(items.length===1)await submitGrant("equipmentSend",{...body,...items[0]},desc);else await submitGrant("equipmentBatch",{...body,items},desc);state.equipment=[];renderEquipment();});
}
async function loadHistory(){try{const {account}=accountParams();const r=await rpc("history",{account});if(state.account?.account_id!==account)return;const el=$("historyRows");el.innerHTML="";for(const row of r.history||[]){const div=document.createElement("div");div.className="history-row";div.innerHTML=`<b>${esc(row.reason)}</b><div>${esc(row.at)} · 角色 ${esc(row.character_id)} · ${esc(row.grant_id)}</div><details><summary>请求与回执</summary><pre>${esc(JSON.stringify({request:row.request,receipt:row.receipt},null,2))}</pre></details>`;el.appendChild(div);}if(!(r.history||[]).length)el.textContent="此账号暂无完整 GM 发放记录。";}catch(e){notice(e.message,true);}}
function bindHistory(){
 $("btnHistory").onclick=loadHistory;
 $("btnLegacyMail").onclick=async()=>{try{const {account}=accountParams();const rows=await rpc("mailList",{account,status:$("legacyStatus").value});if(state.account?.account_id!==account)return;const el=$("legacyRows");el.innerHTML="";for(const m of rows||[]){const div=document.createElement("div");div.className="history-row";div.innerHTML=`记录 ${esc(m.id)} · 角色 ${esc(m.to_character_id)} · 物品 ${esc(m.template)} × ${esc(m.amount)} · ${esc(m.status)} <button class="btn ghost">撤销旧管理记录</button>`;const btn=div.querySelector("button");btn.disabled=!["unread","read"].includes(m.status);btn.onclick=()=>writing(async()=>{if(!["unread","read"].includes(m.status))return;if(!confirm(`撤销旧管理台记录 ${m.id}？不会撤回游戏内邮件。`))return;const r=await rpc("mailRevoke",{id:m.id});notice(receiptText(r));m.status="revoked";btn.textContent="已撤销";});el.appendChild(div);}if(!(rows||[]).length)el.textContent="没有旧管理记录。";}catch(e){notice(e.message,true);}};
}
let pingTimer=0;
async function ping(){if(!state.logged||state.busy)return;try{const r=await rpc("ping");$("chipSrv").textContent=`${state.base} · ${r.ms}ms`;$("chipSrv").className="chip ok";}catch(e){$("chipSrv").textContent="连接异常（请核对登录）";$("chipSrv").className="chip err";}}
function pingLoop(){clearInterval(pingTimer);ping();pingTimer=setInterval(ping,20000);}
function bindSettings(){
 $("btnSetBrowse").onclick=()=>browse("setClientDir");
 $("btnSetApply").onclick=()=>writing(async()=>{const dir=$("setClientDir").value.trim();const r=await rpc("setClientDir",{dir});state.config.client_dir=dir;state.filters=null;applyResource(r.resource);$("clientDir").value=dir;$("itemList").textContent="正在准备新客户端资源…";$("itemDetail").classList.add("hidden");await rpc("quickResources");notice("客户端目录已应用；返回完整 GM 后重新核对云端资源。");});
 $("btnRebuild").onclick=()=>writing(async()=>{await rpc("rebuildCache");state.filters=null;applyResource({state:"preparing",text:"正在重建索引…"});notice("仅重建当前客户端的物品缓存，界面数据保持。");});
 $("btnPing").onclick=ping;
 $("btnBackend").onclick=()=>rpc("openBackend").catch(e=>notice(e.message,true));
 $("btnLogout").onclick=async()=>{if(state.busy)return;await writing(async()=>{await rpc("logout");state.logged=false;clearInterval(pingTimer);state.account=null;state.target=null;location.reload();});};
}
document.addEventListener("DOMContentLoaded",async()=>{bindChrome();bindLogin();bindAccount();bindItems();bindMail();bindEquipment();bindHistory();bindSettings();document.querySelectorAll(".nav-btn").forEach(b=>b.onclick=()=>selectPanel(b.dataset.panel));renderCart();renderEquipment();try{const init=await rpc("init");state.config=init.config;$("verText").textContent=init.version;fillConfig();applyResource(init.resource);if(init.logged_in){if(!location.search.includes("quick=1")){location.href="full/index.html#gm";return;}state.logged=true;state.base=init.base;state.user=state.config.username;$("loginOverlay").classList.add("hidden");$("main").classList.remove("hidden");$("setSrvInfo").textContent=`${state.base} · ${state.user}`;await rpc("quickResources");const full=document.createElement("button");full.textContent="返回完整 GM";full.className="btn";full.onclick=()=>location.href="full/index.html#gm";$("btnLogout").before(full);pingLoop();}if(init.resource.state==="ready")await loadFilters();}catch(e){notice(e.message,true);}resourcePoll=setInterval(()=>{if(!state.busy&&state.resource?.state!=="ready")refreshResource();},1500);});
