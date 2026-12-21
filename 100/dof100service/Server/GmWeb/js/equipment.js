(()=>{let m=null,w=0,N=0,F=0,q="",H=null,M="",K=null,o=null,z=0;async function ee(e){const t=++z;o={loading:!0},window.updateEquipmentControls();try{const l=await api(`items/${e.id}`);if(t!==z)return;o=l}catch(l){if(t!==z)return;o={error:l.message,notImplemented:l.notImplemented}}const a=$("#equipment-upgrade"),n=$("#equipment-forging"),c=$("#equipment-count");a.max=String(o.reinforceMaximum??31),n.max=String(o.forgeMaximum??8),c.max=String(D()),a.title=o.reinforceRefusal||"",n.title=o.forgeRefusal||"",window.updateEquipmentControls()}const W=()=>window.GmCapabilities?.implemented("give.amplify")===!1,j=()=>o?.grant||"mail",R=()=>["grant","creature","talisman"].includes(j()),G=()=>["creature","talisman"].includes(j())&&(o?.maximumCount??0)>9,D=()=>G()?o.maximumCount:Math.min(9,o?.maximumCount??9),k=new Map,U=["普通","高级","稀有","神器","史诗","勇者","传说","神话"];let Q=!1,setInfo=null,setLoading=0,setLoadPromise=null;const setSent=new Map;async function te(){if(!Q)try{const e=await api("item-labels"),t=(e.presentRarities||[]).map(Number).filter(Number.isInteger).sort((l,u)=>l-u);if(!t.length)return;for(const l of t)U[l]=e.rarities?.[l]||U[l]||`品质 ${l}`;const a=$("#item-rarity"),n=a.value;a.replaceChildren();const c=d("option","全部品质");c.value="-1",a.append(c);for(const l of t){const u=d("option",U[l]);u.value=String(l),a.append(u)}a.value=[...a.options].some(l=>l.value===n)?n:"-1",Q=!0}catch{}}const I={武器与称号:{weapon:"武器","title name":"称号"},防具:{coat:"上衣",pants:"下装",shoulder:"肩部",waist:"腰带",shoes:"鞋子"},首饰与特殊装备:{amulet:"项链",wrist:"手镯",ring:"戒指",support:"辅助装备","magic stone":"魔法石",earring:"耳环"}};I.护石={talisman:"护石"},I.时装={"hat avatar":"帽子","hair avatar":"头部","face avatar":"脸部","breast avatar":"胸部","coat avatar":"上衣","pants avatar":"下装","waist avatar":"腰带","shoes avatar":"鞋","skin avatar":"皮肤","weapon avatar":"武器装扮"},I.光环={"aurora avatar":"光环装扮"},I.宠物与宠物装备={creature:"宠物 / 宠物蛋","artifact red":"红色宠物装备","artifact blue":"蓝色宠物装备","artifact green":"绿色宠物装备"},I.武器外观卡={"skin-card":"选武器做外观卡"};const E=()=>q==="skin-card",P=Object.assign({},...Object.values(I)),_=new Set(Object.keys(I.时装)),V=e=>_.has(e)?`时装·${P[e]}`:P[e]||e,X=e=>e&&(e.type==="creature"||e.type.startsWith("artifact ")),A=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"],d=(e,t,a)=>{const n=document.createElement(e);return t!==void 0&&(n.textContent=t),a&&(n.className=a),n},Y=e=>{const t=String(e||"").split(",").map(n=>n.trim().replace(/^\[|\]$/g,"")).filter(Boolean);if(!t.length||t.includes("all"))return String((1n<<BigInt(A.length))-1n);let a=0n;for(const n of t){const c=A.indexOf(n);c>=0&&(a|=1n<<BigInt(c))}return String(a)};function T(){$("#item-job").value=window.GmLastStatus?.nativeEditing===false?"":A[selected?.classId]??""}function Z(e,t){e.classList.remove("loaded"),e.onload=()=>e.classList.add("loaded"),e.onerror=()=>e.classList.remove("loaded"),e.src=`/api/equipment/${t}/icon`}function J(){const e=$("#item-category-nav");e.replaceChildren();function t(a,n){const c=d("button",n,"cat"+(q===a?" active":""));c.type="button",c.onclick=()=>{q=a,J(),C()},e.append(c)}t("","全部装备");for(const[a,n]of Object.entries(I)){e.append(d("div",a,"group-title"));for(const[c,l]of Object.entries(n))t(c,l)}}const O=(()=>{let e=null,t=null,a="";const n=new Map,c=[],l=()=>window.GmCapabilities?.implemented("give.skin-card")===!1,u=i=>i.attachType==="[account]"?"账号绑定外观卡":i.attachType==="[trade]"?"无法交易外观卡":"外观卡",b=i=>i.attachType==="[account]"?"只能同账号邮寄":i.attachType==="[trade]"?"不能交易、不能寄出":"",g=()=>(e||[]).find(i=>String(i.itemId)===$("#skin-card-ticket").value)||null;function s(i){return l()?`未实现：${window.GmCapabilities.note("give.skin-card")||"服务端还没有武器外观卡"}`:onlineMailReady?selected?g()?busy?"正在处理上一项操作。":(BigInt(i.jobs)&1n<<BigInt(selected.classId))===0n?"这件武器不适用于当前角色职业。":"":a||(t?"正在读取外观卡模板…":"请先选外观卡模板。"):"请先选择角色。":"本地服务暂不能发放物品（GM 接口未连接或物品规则未加载）。"}const p=(i,v)=>{const y=s(v);i.disabled=!!y,i.title=y};function r(){const i=$("#skin-card-bar"),v=$("#skin-card-ticket");if(i.hidden=!E(),!E())return;const y=v.value;v.replaceChildren();for(const h of e||[])v.append(new Option(`${u(h)} #${h.itemId}${h.name?` · ${h.name}`:""}${b(h)?`（${b(h)}）`:""}`,String(h.itemId)));y&&[...v.options].some(h=>h.value===y)&&(v.value=y),v.disabled=busy||!e?.length,$("#skin-card-state").textContent=a||(t?"正在读取外观卡模板…":e?.length?"先选卡模板，再在下方武器行点“发外观卡”：经游戏邮件发放，原武器身份写在卡上，到游戏邮箱领取。服务端按皮肤规则核对本职业与等级，未核实的专用武器许可会拒绝。":"服务端没有可发的外观卡模板。");for(const[h,L]of c)p(h,L)}function B(){if(l()){a=`未实现：${window.GmCapabilities.note("give.skin-card")||"服务端还没有武器外观卡"}`,r();return}e||t||(t=api("skin-cards").then(i=>{e=Array.isArray(i)?i:[],a=""},i=>{e=null,a=i.notImplemented?`未实现：${i.message}`:i.message}).finally(()=>{t=null,r()}),r())}async function f(i){const v=s(i);if(v){message(v,"warning","不能发放");return}const y=g(),h={id:selected.id,name:selected.name};if(!confirm(`给「${h.name}」发一张${u(y)}（#${y.itemId}），外观取自 ${i.name}（#${i.id}）？经游戏邮件发放，到邮箱领取。`))return;const L=JSON.stringify([h.id,y.itemId,i.id]);n.has(L)||n.set(L,crypto.randomUUID()),busy=!0,lock(),r();try{await api(`characters/${h.id}/skin-card`,{requestId:n.get(L),ticket:y.itemId,weapon:i.id}),n.delete(L),await afterMailDelivery(h,`${i.name}${y.name||"的外观卡"}`,1)}catch(S){(S.notImplemented||S.confirmed&&S.httpStatus<500&&S.httpStatus!==408)&&n.delete(L),message(S.message,S.notImplemented?"warning":"error",S.notImplemented?"未实现":"没有发放")}finally{busy=!1,lock(),r()}}return $("#skin-card-ticket").onchange=r,document.addEventListener("dnf100:state-changed",r),{load:B,render:r,send:f,reset:()=>{c.length=0},track:(i,v)=>{c.push([i,v]),p(i,v)}}})();
function equipmentName(item) {
    const name = d("span", item.name);
    const path = typeof item.path === "string" ? item.path : "";
    const file = path.split(/[\\/]/).pop();
    const text = [item.jobLabel, file].filter(Boolean).join(" · ");
    if (text) {
        const source = d("small", text, "item-source");
        if (path) source.title = path;
        name.append(source);
    }
    return name;
}
// 邮件只核对投递资格，职业和等级由游戏在穿戴时判断。目录的 jobs 可以是 PVF 文字标签。
function equipmentRefusal() {
    if (!selected) return "请先选择收件角色。";
    if (!m) return "请先选择装备。";
    if (!o || o.loading) return "正在向服务端核对这件物品…";
    if (o.error || o.grantable !== true) return o.error || o.refusal || "这件物品不能经邮件发放。";
    if (j() === "mail") {
        // S9A1 verifies mail eligibility on the server, separately from wearing the item.
        if (typeof window.GmLastStatus?.nativeEditing === "boolean") return "";
    } else if (!R()) return "不支持该发放方式。";
    if (!X(m) && (!/^[0-9]+$/.test(m.jobs) || (BigInt(m.jobs) & (1n << BigInt(selected.classId))) === 0n))
        return "该装备不适用于当前角色职业。";
    return "";
}
function mailEquipment() {
    return {
        upgradeLevel: Number($("#equipment-upgrade").value),
        amplifyType: Number($("#equipment-amplify").value),
        forgingLevel: Number($("#equipment-forging").value)
    };
}
function updateUpgradeControls() {
    const amplify = $("#equipment-amplify"), limit = o?.reinforceMaximum ?? 31;
    const refusal = W() ? window.GmCapabilities.note("give.amplify") || "当前服务端不支持增幅。" : o?.amplifyRefusal;
    // 发送时临时锁定表单，保留所选属性和请求参数，便于原样重试。
    amplify.disabled = busy || !o || o.loading || !!o.error || !!refusal;
    amplify.title = refusal || "";
    if (refusal) amplify.value = "0";
    const active = Number(amplify.value) > 0;
    $("#equipment-upgrade-label").textContent = o?.remodel ? "改造阶段" : active ? "增幅等级" : "强化等级";
    $("#equipment-upgrade-hint").textContent = o?.remodel
        ? "0～" + limit + "，改造装备不支持增幅与锻造。"
        : refusal || ("0～" + limit + (active ? "，按所选异次元属性增幅。" : "，选择异次元属性后变为增幅。"));
    $("#equipment-upgrade").disabled = busy || !!o?.reinforceRefusal;
    $("#equipment-forging").disabled = busy || m?.type !== "weapon" || !!o?.forgeRefusal;
    $("#equipment-count").disabled = busy;
}
window.updateEquipmentControls=()=>{const t=equipmentRefusal(),a=[[$("#equipment-upgrade"),o?.reinforceMaximum],[$("#equipment-forging"),o?.forgeMaximum],[$("#equipment-count"),D()]],n=R()?onlineAdminReady?selected?.accountOnline?"此账号有角色在游戏中：直接放入栏位需要先返回选角或退出游戏。":"":"本地服务暂不能直接写入角色栏位（在线判断未接入）。":"",c=a.find(([p,r])=>r!=null&&Number(p.value)>r);updateUpgradeControls();updateSetControls();m&&o&&!o.loading&&R()&&($("#equipment-upgrades").hidden=!0),$("#equipment-send").disabled=!onlineMailReady||busy||!!window.GmOperationActivity?.pending()||!!t||!!c||!!n,$("#mail-state").textContent=M||(onlineMailReady?t||n||(c?`超过游戏内上限：最多 ${c[1]}。`:j()==="grant"?gmSaveText("直接放进时装栏或称号槽（账号需离线），重新进入角色后可见。","仅支持已核对的称号模板，写入后请在游戏中核对。"):j()==="talisman"?gmSaveText("直接放进护石栏（账号须离线），孔位由服务端按护石领域政策生成；重新进入角色后可见。","当前游戏服尚未支持完整的护石栏直发。"):j()==="creature"?gmSaveText("直接放进宠物栏（账号需离线），重新进入角色后可见。","当前游戏服尚未支持完整的宠物栏直发。"):"邮件发放不限角色等级和职业，穿戴时仍需满足装备要求。"):"本地服务暂不能发放物品（GM 接口未连接或物品规则未加载）。"),$("#mail-form .mail-dialog-heading .hint").textContent=R()?"直接放入角色栏位":"通过游戏邮件发放物品",$("#mail-form .mail-field small").textContent=G()?`一次最多 ${D()} 个。`:R()?"每批最多 9 件。":"每次最多 "+D()+" 件，每件单独一封邮件。"};
function setKey(target, info, equipment) {
    return [target.id, info.id, JSON.stringify(equipment)].join(":");
}
function updateSetControls() {
    if (!setInfo || !selected) return;
    const progress = setSent.get(setKey(selected, setInfo, mailEquipment()));
    const left = setInfo.items.filter(item => !progress?.has(item.id)).length;
    const job = selected.classId;
    $("#equipment-set-meta").textContent = (Number.isInteger(job) ? "当前职业「" + (A[job] || job) + "」" : "")
        + "剩余 " + left + " 件，采用下方等级和属性";
    const button = $("#equipment-set-send");
    button.textContent = left < setInfo.count ? "继续发放整套（剩余 " + left + " 件）" : "一键发放整套（" + left + " 件）";
    button.disabled = !onlineMailReady || busy || !!window.GmOperationActivity?.pending() || !!equipmentRefusal() || !left;
}
async function loadSet(item) {
    const card = $("#equipment-set-card");
    if (!card) return;
    const token = ++setLoading;
    setInfo = null;
    card.hidden = true;
    if (!item || !(item.setId > 0) || E()) return;
    try {
        const job = Number.isInteger(selected?.classId) ? selected.classId : -1;
        const info = await api("sets/" + item.setId + (job >= 0 ? "?job=" + job : ""));
        if (token !== setLoading || !m || m.id !== item.id) return;
        setInfo = info;
        $("#equipment-set-items").textContent = info.items.map(i => i.name).join("、");
        $("#equipment-set-title").textContent = "检测到套装 · 共 " + info.count + " 件";
        $("#equipment-set-badge").textContent = "套装 #" + info.id;
        updateSetControls();
        card.hidden = false;
    } catch (error) {
        if (token !== setLoading) return;
        setInfo = null;
        card.hidden = true;
        message(error.message || "套装读取失败", "warning", "未检测到可发放套装");
    }
}
async function sendSet() {
    if (busy || !onlineMailReady) return;
    if (setLoadPromise) await setLoadPromise;
    if (!m || !setInfo || !selected || j() !== "mail" || $("#equipment-set-send").disabled) return;
    if (!$("#equipment-upgrade").reportValidity() || !$("#equipment-forging").reportValidity()) return;
    const info = setInfo, target = selected, options = mailEquipment();
    const progressKey = setKey(target, info, options);
    let progress = setSent.get(progressKey);
    if (!progress) setSent.set(progressKey, progress = new Set());
    const remaining = info.items.filter(item => !progress.has(item.id));
    if (!remaining.length) return;
    const attribute = options.amplifyType ? $("#equipment-amplify").selectedOptions[0].textContent + "增幅" : "强化";
    const settings = attribute + " +" + options.upgradeLevel + (options.forgingLevel ? "，武器锻造 +" + options.forgingLevel : "");
    if (!window.confirm("给「" + target.name + "」发放套装 #" + info.id + "，按" + settings + "逐件邮寄 "
        + remaining.length + " 件？\n如需调整等级或增幅属性，请取消后在发放窗口选择。")) return;
    busy = true;
    lock();
    M = "";
    let delivered = 0;
    try {
        for (const item of remaining) {
            const equipment = {...options, forgingLevel: item.type === "weapon" ? options.forgingLevel : 0};
            const key = "set:" + progressKey + ":" + item.id;
            if (!k.has(key)) k.set(key, crypto.randomUUID());
            try {
                await api("characters/" + target.id + "/equipment-mail", {requestId: k.get(key), itemId: item.id, count: 1, equipment});
            } catch (error) {
                if (error.confirmed && error.httpStatus < 500 && error.httpStatus !== 408) k.delete(key);
                throw new Error(item.name + "（#" + item.id + "）：" + error.message);
            }
            k.delete(key);
            progress.add(item.id);
            delivered++;
        }
        message("已向「" + target.name + "」发放套装 #" + info.id + " 共 " + delivered + " 件，" + settings + "。", "success", "整套已发放");
        x(true);
        await refresh();
    } catch (error) {
        M = "整套发放中断，剩余 " + (remaining.length - delivered) + " 件。保持相同设置重试只补发未发送成员。"
            + error.message;
        $("#mail-state").textContent = M;
        message(M, "error", "整套发放中断");
    } finally {
        busy = false;
        lock();
    }
}
function x(e=!1){busy&&e!==!0||($("#mail-overlay").classList.add("hidden"),H?.focus())}function ae(e,t){setInfo=null,++setLoading,setLoadPromise=null,$("#equipment-set-card").hidden=!0,M="",m=e;const detail=ee(e);H=t,$("#mail-item-name").textContent=m.name,$("#mail-item-name").className=`rarity-${m.rarity}`,$("#mail-item-meta").textContent=`#${m.id} · ${V(m.type)} · Lv.${m.level} · 耐久 ${m.durability}`,$("#mail-target").textContent=selected?.name||"请选择角色",Z($("#mail-item-icon-image"),m.id),$("#equipment-count").value=1,$("#equipment-upgrade").value=0,$("#equipment-amplify").value=0,$("#equipment-forging").value=0,$("#equipment-upgrades").hidden=X(m)||m.type==="title name"||m.type==="aurora avatar"||_.has(m.type)||m.server&&!P[m.type],$("#equipment-forging").disabled=m.type!=="weapon",$("#mail-overlay").classList.remove("hidden"),window.updateEquipmentControls(),$("#equipment-count").focus(),setLoadPromise=Promise.all([detail,loadSet(e)])}["#equipment-upgrade","#equipment-forging","#equipment-count","#equipment-amplify"].forEach(e=>$(e).addEventListener("input",()=>window.updateEquipmentControls()));async function C(e=!0){te(),O.reset(),O.render(),E()&&O.load(),e&&(w=0);const t=++F,a=Number($("#item-page-size").value),n=$("#item-results");n.replaceChildren();let c=d("tr"),l=d("td","正在读取物品…","hint");l.colSpan=7,c.append(l),n.append(c);try{let u;if(_.has(q)){if(window.GmCapabilities?.implemented("give.browse")===!1)throw Object.assign(Error(`未实现：${window.GmCapabilities.note("give.browse")||"服务端还没有分类浏览"}`),{notImplemented:!0});const s={kind:"equipment",type:`[${q}]`,q:$("#item-query").value,offset:w,limit:a,minLevel:$("#item-min-level").value||0,maxLevel:$("#item-max-level").value||150};Number($("#item-rarity").value)>=0&&(s.rarity=$("#item-rarity").value),$("#item-job").value&&(s.job=`[${$("#item-job").value}]`);const p=await api("server-items/browse?"+new URLSearchParams(s));u={total:p.total,items:p.rows.map(r=>({id:r.id,name:r.name,level:r.level,rarity:r.rarity,type:String(r.type).replace(/^\[|\]$/g,""),jobs:Y(r.jobs),jobLabel:r.jobLabel,path:r.path,durability:"—",server:!0,setId:r.setId}))}}else u=await api("equipment?"+new URLSearchParams({q:$("#item-query").value,type:E()?"weapon":q,offset:w,limit:a,minLevel:$("#item-min-level").value||0,maxLevel:$("#item-max-level").value||150,rarity:$("#item-rarity").value,job:A.indexOf($("#item-job").value)}));let b=!1;const g=$("#item-query").value.trim();if(!_.has(q)&&q===""&&g&&w===0&&!u.items.length&&window.GmCapabilities?.implemented("give.search")===!0){let s=[];try{s=await api("server-items?"+new URLSearchParams({q:g,limit:a}))}catch{}const p=s.filter(r=>r.kind==="equipment").map(r=>({id:r.id,name:r.name,level:r.minimumLevel??0,rarity:null,type:String(r.type).replace(/^\[|\]$/g,""),jobs:Y(""),jobLabel:r.jobLabel,path:r.path,durability:"—",server:!0,setId:r.setId}));p.length&&(u={total:p.length,items:p},b=!0)}if(t!==F)return;N=u.total,n.replaceChildren();for(const s of u.items){const p=d("tr");p.append(d("td",s.id));const r=d("td",void 0,`rarity-${s.rarity}`),B=d("span",void 0,"item-name-with-icon"),f=d("span",void 0,"item-result-icon");f.dataset.itemId=s.id,f.tabIndex=0,f.setAttribute("aria-label",s.name+" 详情"),f.append(d("span","物"));const i=d("img");i.alt="",i.loading="lazy",Z(i,s.id),f.append(i),B.append(f,equipmentName(s)),r.append(B),p.append(r,d("td",s.level),d("td",s.rarity==null?"—":U[s.rarity]||s.rarity),d("td",V(s.type)),d("td","1"));const v=d("td"),y=d("button",E()?"发外观卡":"发放","mini");y.type="button",E()?(y.onclick=()=>O.send(s),O.track(y,s)):y.onclick=()=>ae(s,y),v.append(y),s.setId>0&&!E()&&(()=>{const setBtn=d("button","整套","mini set-row-action");setBtn.type="button";setBtn.title="检测到套装：打开并发放当前职业的整套";setBtn.onclick=async()=>{ae(s,y),await setLoadPromise,sendSet()};v.append(setBtn)})(),p.append(v),n.append(p)}if(!u.items.length){const s=d("tr"),p=d("td","没有找到物品","hint");p.colSpan=7,s.append(p),n.append(s)}$("#item-total").textContent=b?`服务端检索到 ${N.toLocaleString()} 件（GM 索引没有收录的装备）`:`共 ${N.toLocaleString()} 个匹配`,$("#item-page").textContent=`第 ${Math.floor(w/a)+1} / ${Math.max(1,Math.ceil(N/a))} 页`,$("#item-prev").disabled=w===0,$("#item-next").disabled=w+a>=N}catch(u){n.replaceChildren();const b=d("tr"),g=d("td",u.message,"hint");g.colSpan=7,b.append(g),n.append(b)}}$("#item-search").onsubmit=e=>{e.preventDefault(),C()},$("#item-filter-reset").onclick=()=>{$("#item-search").reset(),T(),q="",J(),C()},$("#item-prev").onclick=()=>{w=Math.max(0,w-Number($("#item-page-size").value)),C(!1)},$("#item-next").onclick=()=>{w+=Number($("#item-page-size").value),C(!1)},$("#item-page-size").onchange=()=>C(),$("#mail-close").onclick=x,$("#mail-cancel").onclick=x,$("#mail-overlay").onclick=e=>{e.target===$("#mail-overlay")&&x()},document.addEventListener("keydown",e=>{if(!$("#mail-overlay").classList.contains("hidden")&&(e.key==="Escape"&&x(),e.key==="Tab")){const t=[...$("#mail-form").querySelectorAll("button,input,select")].filter(a=>!a.disabled);e.shiftKey&&document.activeElement===t[0]?(e.preventDefault(),t.at(-1).focus()):!e.shiftKey&&document.activeElement===t.at(-1)&&(e.preventDefault(),t[0].focus())}}),document.addEventListener("dnf100:character-selected",()=>{busy||x();const e=selected!=null&&selected.id===K;K=selected?.id??null,e||T(),window.updateEquipmentControls(),document.querySelector('[data-panel="give"]').hidden||C(!e)}),document.querySelector('[data-tab="give"]').addEventListener("click",()=>{T(),C()}),$("#mail-form").onsubmit=async e=>{if(e.preventDefault(),busy||!onlineMailReady||$("#equipment-send").disabled||equipmentRefusal())return;const t=Number($("#equipment-count").value);if(!Number.isInteger(t)||t<1||t>D())return;if(R()){if(!onlineAdminReady||selected.accountOnline)return;const g=j(),s={id:selected.id,name:selected.name},p=m.id,r=`${g}:${s.id}:${p}:${t}`;k.has(r)||k.set(r,crypto.randomUUID());const B={requestId:k.get(r),itemIds:G()?[p]:Array(t).fill(p),value:G()?t:1,revision:selected.revision};M="",busy=!0,lock();try{const f=await api(`characters/${s.id}/${g}`,B);k.delete(r),x(!0),message(f.message||gmSaveText("已放入角色栏位，重新进入角色后可见。","已写入角色栏位存档。")),await refresh()}catch(f){(f.notImplemented||f.confirmed&&f.httpStatus<500&&f.httpStatus!==408)&&k.delete(r),M=f.message,$("#mail-state").textContent=f.message,message(f.message,f.notImplemented?"warning":"error",f.notImplemented?"未实现":f.reason==="gm_account_online"?"请先下线":f.reason==="gm_revision_changed"?"数据已变化":"没有放入"),["gm_revision_changed","gm_account_online"].includes(f.reason)&&refresh()}finally{busy=!1,lock()}return}const a={id:selected.id,name:selected.name},n=m.name,c=a.id,l=m.id,u=mailEquipment(),b=`${c}:${l}:${t}:${JSON.stringify(u)}`;k.has(b)||k.set(b,crypto.randomUUID()),M="",busy=!0,lock();try{const g=await api(`characters/${c}/equipment-mail`,{requestId:k.get(b),itemId:l,count:t,equipment:u});k.delete(b),x(!0),await afterMailDelivery(a,n,t,g)}catch(g){if(g.confirmed&&g.httpStatus<500&&g.httpStatus!==408)k.delete(b);M=g.message,$("#mail-state").textContent=g.message,message(g.message,"error","邮件未发送")}finally{busy=!1,lock()}},$("#equipment-set-send").onclick=()=>sendSet(),T(),J(),C()})();
