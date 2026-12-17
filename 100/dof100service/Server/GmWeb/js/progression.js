(()=>{const y=document.createElement("section");y.className="gm-progression",y.innerHTML=`<h3>角色进阶</h3><div class="progression-actions">
    <button class="write" type="button" data-progress-action="grow">转职 / 觉醒</button>
    <button class="write" type="button" data-progress-action="complete-quests">一键完成主线任务</button>
    <button class="write" type="button" id="ozma-guide" title="请先切换到 CH.78" hidden disabled>奥兹玛单人建团</button>
    <button class="write" type="button" id="ozma-guide-start" title="请先在 CH.78 创建单人引导队" hidden disabled>开始奥兹玛引导</button>
    <button class="write" type="button" data-progress-action="unlock-special-slots">开启特殊装备槽</button>
    <button class="write" type="button" data-progress-action="set-sp">设置当前 SP</button>
    <button class="write" type="button" data-progress-action="set-tp">设置 TP 加成</button>
    <button class="write" type="button" data-progress-action="black-diamond">开通 / 续期黑钻</button>
    <button class="write" type="button" data-progress-action="expertjob">副职业</button>
    <button class="write" type="button" data-progress-action="creature-effect">宠物特效</button>
    <button class="write" type="button" data-progress-action="reset-skills">洗点</button>
    <button class="write" type="button" data-progress-action="reset-fatigue">重置今日疲劳</button>
    <button class="write" type="button" data-progress-action="pvp-exp">设置决斗经验</button>
    <button class="write" type="button" data-progress-action="pvp-rank">设置段位积分</button>
  </div>`,document.querySelector('[data-panel="overview"]').prepend(y);const c=document.createElement("dialog");c.className="progression-dialog",c.innerHTML=`<form><div class="progression-heading"><h3 id="progression-title"></h3>
    <button type="button" data-close aria-label="关闭">×</button></div>
    <p id="progression-owner"></p><div id="progression-fields"></div>
    <p id="progression-summary"></p><p id="progression-status" role="status"></p>
    <div class="progression-footer"><button type="button" data-close class="secondary">取消</button>
    <button type="submit" id="progression-submit" disabled>确认</button></div></form>`,c.setAttribute("aria-labelledby","progression-title"),document.body.append(c);const e=n=>c.querySelector(`#progression-${n}`),f=new Map;let p=null,o="",s=null,g=0,d=!1,b=null;const $=()=>{d||(g++,c.close())};c.querySelectorAll("[data-close]").forEach(n=>n.onclick=$),c.addEventListener("cancel",n=>{d?n.preventDefault():g++}),document.addEventListener("dnf100:character-selected",()=>{p&&p.id!==selected?.id&&$()});function x(){if(!s)return"读取角色状态…";const issue=window.GmCapabilities?.progressIssue(o);if(issue)return issue;if(s.requiresReselect)return"请先返回选择角色页面，再重新打开此窗口。";if(["pvp-exp","pvp-rank"].includes(o)&&!s.pvp)return"服务端未加载本版决斗资料。";if(o==="set-tp"&&!s.customizationUnlocked)return"本版 TP 从 Lv50 起开放，当前等级还没有 TP。";if(o==="complete-quests")return s.mainQuestIssue||(s.questCount?"":"暂无待完成的主线任务。");if(o==="grow")return growIssue();if(o==="unlock-special-slots"&&(s.specialSlotFlags&19)===19)return"三个槽位均已开启。";if(o==="reset-fatigue"&&!s.fatigueUsed)return"今日还没有消耗疲劳。";if(o==="creature-effect"){if(s.editable===!1)return"此账号有角色在游戏中，请先返回选角或退出游戏。";if(!b?.length)return"服务端没有可发的宠物特效。"}if(o==="expertjob"){if(s.editable===!1)return"此账号有角色在游戏中，请先返回选角或退出游戏。";const n=Number(e("job")?.value??0);if(!n)return s.job?"":"当前没有副职业，不需要清除。";if(!s.levelLimit)return`角色 Lv.${s.characterLevel} 还不能学副职业（允许的副职业等级上限为 0）。`;const r=h(n),a=Number(e("sp")?.value);if(!Number.isInteger(a)||a<1||a>r)return`请输入 1 至 ${r} 之间的等级。`}return""}
// 建团与开始都操作当前在线角色，队伍状态由服务端校验。
const ozmaGuide=y.querySelector("#ozma-guide");
const ozmaStart=y.querySelector("#ozma-guide-start");
function updateOzmaGuide(){
    for(const button of [ozmaGuide,ozmaStart]){
        button.hidden=selected?.accountName!=="local"||!onlineAdminReady
            ||window.GmCapabilities?.implemented("raid."+button.id)!==true;
        button.disabled=button.hidden||busy||!!window.GmOperationActivity?.pending();
    }
}
document.addEventListener("dnf100:state-changed",updateOzmaGuide);
ozmaGuide.onclick=()=>runOzmaGuide(false);
ozmaStart.onclick=()=>runOzmaGuide(true);
async function runOzmaGuide(start){
    updateOzmaGuide();
    if((start?ozmaStart:ozmaGuide).disabled)return;
    const {id,name}=selected;
    const prompt=start
        ?`确认使用「${name}」在 CH.78 开始奥兹玛引导？\n\n仅适用于已创建的单人引导队。确认后请等待 3 秒。`
        :`请先使用「${name}」切换到 CH.78，等频道加载完成后再确认。\n\n本次只创建单人引导队，不会自动开战。准备好后请点击网页上的“开始奥兹玛引导”。`;
    if(!window.confirm(prompt))return;
    if(selected?.id!==id||busy)return;
    busy=true;
    lock();
    try{
        const result=await api(`characters/${id}/ozma-guide${start?"/start":""}`,{});
        message(result.message);
    }catch(error){
        message(error.message,true);
    }finally{
        busy=false;
        lock();
    }
}
const awakeningNames=["未觉醒","一次觉醒","二次觉醒","三次觉醒"];
const awakeningLevels=[0,50,75,100];
function growIssue(){
    if(s.growIssue)return s.growIssue;
    if(s.editable===false)return gmSaveText("请先让该账号退出游戏。","转职或觉醒前，请让所有账号退出游戏，包括选角界面。");
    if(!s.branches?.length)return "当前职业没有可用的转职分支。";
    const branch=s.branches.find(item=>String(item.id)===e("branch").value);
    if(!branch)return "请选择转职分支。";
    if(!branch.awakenings?.length)return "所选分支没有可用的觉醒阶段。";
    const value=e("awakening").value,stage=Number(value);
    if(value===""||!branch.awakenings.includes(stage))return "请选择觉醒阶段。";
    if(branch.id===s.growType&&stage===s.subGrowType)return "转职分支和觉醒阶段与当前相同，请选择新的目标。";
    if(window.GmLastStatus?.nativeEditing===true&&s.level<awakeningLevels[stage])
        return `${awakeningNames[stage]}需要达到 Lv.${awakeningLevels[stage]}。`;
    return "";
}
function renderGrow(){
    const branches=s.branches||[],native=window.GmLastStatus?.nativeEditing===true;
    e("fields").innerHTML=`<div class="progression-selects"><label>转职分支<select id="progression-branch" required></select></label>
      <label>觉醒阶段<select id="progression-awakening" required></select></label></div>`;
    const branch=e("branch"),awakening=e("awakening");
    const current=branches.find(item=>item.id===s.growType);
    if(!current)branch.add(new Option(s.growType===0?"未转职，请选择分支":"请选择转职分支",""));
    for(const item of branches){
        const name=item.name&&!item.name.startsWith("<")?item.name:item.id===0?"未转职":`转职 ${item.id}`;
        branch.add(new Option(`${name} (${item.id})`,item.id));
    }
    branch.value=current?String(current.id):"";
    const blocked=!!s.growIssue||s.editable===false;
    branch.disabled=blocked||!branches.length;
    function update(){
        const issue=x();
        e("status").textContent=issue||gmSaveText("重新进入角色后生效。","保存前请让所有账号退出游戏，包括选角界面。");
        e("submit").disabled=!!issue;
    }
    function stages(){
        const selected=branches.find(item=>String(item.id)===branch.value);
        const options=selected?.awakenings||[];
        awakening.replaceChildren();
        if(!options.includes(s.subGrowType))
            awakening.add(new Option(selected?"请选择觉醒阶段":"请先选择分支",""));
        for(const stage of options){
            const minimum=native?awakeningLevels[stage]:0;
            const label=awakeningNames[stage]||String(stage);
            const option=new Option(minimum?`${label}（Lv.${minimum}）`:label,stage);
            option.disabled=!!minimum&&s.level<minimum;
            awakening.add(option);
        }
        awakening.value=options.includes(s.subGrowType)?String(s.subGrowType):"";
        awakening.disabled=blocked||!options.length;
    }
    branch.onchange=()=>{stages();update()};
    awakening.onchange=update;
    stages();
    e("summary").textContent=gmSaveText(
        "更换转职或觉醒阶段将重置已学技能及技能栏，SP / TP 按新分支重新计算。等级、经验和装备保留。",
        "保存后将重置两页技能加点、技能栏和已有的决斗配点。等级、经验、装备、任务进度和 SP / TP 加成保留。");
}
function h(n){const r=s.jobs?.find(a=>a.id===n);return r?Math.min(r.maximumLevel,s.levelLimit):0}function L(){const n=s.jobs||[];e("fields").innerHTML=`<div class="progression-selects"><label>副职业<select id="progression-job"></select></label>
      <label>等级<input id="progression-sp" type="number" min="1" step="1"></label></div>`,e("job").add(new Option(s.job?"清除副职业":"不学（清除）",0));for(const l of n)e("job").add(new Option(`${l.name||"副职业 "+l.id}（最高 Lv.${l.maximumLevel}）`,l.id));e("job").value=String(s.job||n[0]?.id||0);const r=()=>{const l=x();e("status").textContent=l||gmSaveText("重新进入角色后生效。","修改会写入存档，请在游戏中核对。"),e("submit").disabled=!!l},a=()=>{const l=Number(e("job").value),i=h(l);e("sp").disabled=!l,e("sp").max=String(Math.max(i,1)),e("sp").value=l?String(Math.max(1,Math.min(l===s.job&&s.level||1,i||1))):"",r()};e("job").onchange=a,e("sp").oninput=r,a();const t=s.job?`当前：${s.jobName||"副职业 "+s.job} Lv.${s.level}（经验 ${Number(s.experience).toLocaleString("zh-CN")}，品级 ${s.grade}，耐力 ${s.endurance}，可用配方 ${s.recipes}）。`:"当前未学副职业。";e("summary").textContent=`${t}角色 Lv.${s.characterLevel} 允许的副职业等级上限为 ${s.levelLimit}。同职业只改等级（经验改到该级起点），保留已学配方、品级与耐力；换职业从本版初始状态起（同学习任务）；不扣放弃费用、不删物品。清除时保留放弃标记。`}function C(){const n=i=>new Date(i).toLocaleString("zh-CN"),r=(i,u)=>i&&!i.startsWith("name_")&&!i.endsWith(`#${u}`)?i:null;e("fields").innerHTML='<div class="progression-selects"><label>宠物特效<select id="progression-effect"></select></label></div>';const a=new Map;for(const i of b||[]){const u=new Option(`${r(i.name,i.itemId)||"永久宠物特效"}（#${i.itemId}）`,i.itemId);e("effect").add(u),!r(i.name,i.itemId)&&typeof getItemDisplay=="function"&&getItemDisplay(i.itemId).then(m=>{const v=r(m?.name,i.itemId);v&&(u.text=`${v}（#${i.itemId}）`,a.set(i.itemId,v),l())}).catch(()=>{})}const t=i=>a.get(i)||r((b||[]).find(u=>u.itemId===i)?.name,i)||`永久宠物特效 #${i}`;function l(){const i=s.last,u=i?`最近一次使用：${t(i.itemId)}，${n(i.startedAt)} 开始，${n(i.endsAt)} 到期（${s.active?"服务端记录在效":"已到期"}），${n(i.reuseAfter)} 后可再用${s.coolingDown?"（冷却中）":""}。`:"这个角色还没有使用记录。",m=Math.round(((b||[])[0]?.durationMilliseconds||6e5)/6e4);e("summary").textContent=`${u}发放一件到消耗品页 65..120（独立一件，不合堆；页满服务端会拒绝），直接写入背包，需要账号离线。本版七种永久特效都是无限使用，每次约 ${m} 分钟，角色级共用冷却（本地保守政策）；使用记录只反映服务端，不代表客户端画面，重登不续特效。`}l()}async function w(n,r=null){if(!selected||busy||!onlineAdminReady||window.GmCapabilities?.progressIssue(n)!=="")return;p={...selected},o=n,s=null;const a=++g;e("title").textContent={"creature-effect":"宠物特效","black-diamond":"开通 / 续期黑钻",grow:"转职 / 觉醒",level:"设置等级","complete-quests":"一键完成主线任务","unlock-special-slots":"开启特殊装备槽","set-sp":"设置当前 SP","set-tp":gmLegacyMode()?"设置当前 TP":"设置 TP 加成","reset-skills":"洗点","reset-fatigue":"重置今日疲劳",expertjob:"副职业","pvp-exp":"设置决斗经验","pvp-rank":"设置段位积分"}[n],e("owner").textContent=`${p.name} · ${characterJob(p)} · Lv.${p.level}`,e("fields").replaceChildren(),e("summary").textContent="",e("status").textContent="读取角色状态…",e("submit").disabled=!0,c.showModal();try{const t=await api(`characters/${p.id}/${["expertjob","creature-effect"].includes(n)?n:"progress"}`);if(n==="creature-effect"&&!b&&(b=await api("creature-effects")),a!==g||!c.open)return;if(s=t,n==="creature-effect")C();else if(n==="expertjob")L();else if(["pvp-exp","pvp-rank"].includes(n)&&t.pvp){const{experience:i,grade:u,rankPoints:m,maximumRankPoints:v}=t.pvp,S=n==="pvp-rank";e("fields").innerHTML='<label class="progression-sp">新数值<input id="progression-sp" type="number" min="0" step="1" required></label>',e("sp").max=String(S?v:4294967295),e("sp").value=String(S?m:i),e("summary").textContent=`决斗经验 ${i}，PK 等级 ${u}，段位积分 ${m}。`}else if(n==="grow")renderGrow();else if(n==="set-sp"||n==="set-tp"){
if(gmLegacyMode()){
const isTp=n==="set-tp",name=isTp?"TP":"SP",points=isTp?t.remainingTp:t.remainingSp;
    const maximum=isTp?t.maximumRemainingTp:t.maximumRemainingSp;
    e("summary").textContent=`当前启用第 ${t.activeSkillPage+1} 页，剩余 ${points} 点 ${name}。输入保存后的可用点数，保留已学技能和另一页配点。`;
    e("fields").innerHTML=`<label class="progression-sp">可用 ${name}<input id="progression-sp" type="number" min="0" step="1" required></label>`;
    e("sp").max=String(maximum);
    e("sp").value=String(r??points);

}else{const i=n==="set-tp",u=i?t.maximumBonusTp:t.maximumRemainingSp;e("summary").textContent=i?`等级表 TP ${t.totalTp-t.bonusTp}；当前加成 ${t.bonusTp}；当前第${t.activeSkillPage+1}页剩余 ${t.remainingTp}。设置值替换原有加成，填 0 可清除。保留两页已学的 TP 技能至少需要 ${t.minimumBonusTp} 点加成。`:`当前启用第${t.activeSkillPage+1}页，剩余SP ${t.remainingSp}。填写保存后的可用点数，已学技能保留；另一页共享总额度。为保留另一页配点，本页最低可设为 ${t.minimumRemainingSp}。`,e("fields").innerHTML=`<label class="progression-sp">${i?"TP 加成":"当前可用SP（剩余点数）"}<input id="progression-sp" type="number" min="0" step="1" required></label>`,e("sp").max=String(u),e("sp").value=String(r??(i?t.bonusTp:t.remainingSp))}
}else if(n==="black-diamond"){e("fields").innerHTML='<label class="progression-sp">增加天数<input id="progression-sp" type="number" min="1" max="3650" step="1" value="30" required></label>';const i=t.blackDiamondUntil?new Date(t.blackDiamondUntil*1e3).toLocaleString("zh-CN"):"未开通";e("summary").textContent=`账号黑钻：${t.blackDiamondActive?"生效中":"未生效"}；到期时间：${i}。账号下全部角色共享期限，已开通则从原到期时间续期，过期后从现在起算。黑钻期间：每日疲劳上限 +21（当前 ${t.fatigueLimit??156}）；副本经验 +5%，与经验药的百分比相加、不相乘，通关经验同样 +5%，任务经验不加。会员图标：服务端已在首次就绪时下发，待实测确认。售货机（赫顿玛尔主城）：黑钻生效时两台都能抽，高级黑钻售货机（3 号机，NPC 112）用硬币 2749933，黑钻售货机（1 号机，NPC 80）用硬币 7454（奖池里的变身道具进消耗品页）。硬币可在“发放物品”里按 ID 发。`}else if(n==="level")e("fields").innerHTML='<label class="progression-sp">目标等级<input id="progression-sp" type="number" min="1" step="1" required></label>',e("sp").max=String(t.maximumLevel),e("sp").value=String(Math.min(r??t.maximumLevel,t.maximumLevel)),e("summary").textContent="等级及累计经验按本版 37.9 经验表设置；主线任务、转职觉醒、物品奖励保留原状。";else if(n==="complete-quests"){e("summary").textContent=`将完成 ${t.questCount} 个 Lv.${t.level} 及以下、符合职业和前置条件的主线及关联子任务。保留已选分支，不发放经验、金币或物品。`;const i=document.createElement("details"),u=document.createElement("summary"),m=document.createElement("p");u.textContent="任务编号",m.className="progression-ids",m.textContent=(t.questIds??[]).join(", ")||"暂无待完成任务",i.append(u,m),e("fields").append(i)}else n==="reset-skills"?e("summary").textContent=`两页技能回到当前转职 / 觉醒的本版授予，返还全部 SP 与 TP（当前第${(t.activeSkillPage??0)+1}页剩余 SP ${t.remainingSp??0}、TP ${t.remainingTp??0}）。技能页选择与按键布局保留。`:n==="reset-fatigue"?e("summary").textContent=`今日已用疲劳 ${t.fatigueUsed??0} / 每日上限 ${t.fatigueLimit??156}。重置后当日已用归零（与疲劳药是同一行，黑钻额外计数一起清）。`:(e("summary").textContent="开启辅助装备、魔法石和耳环槽；保留已开启槽位及穿戴物品。",e("fields").textContent=(t.specialSlotFlags&19)===19?"三个槽位均已开启":"待开启特殊装备槽");
if(gmLegacyMode()&&n==="reset-skills")e("summary").textContent="仅重置当前启用的技能页并返还该页 SP 与 TP，另一技能页与按键布局保留。";
if(gmLegacyMode()&&n==="reset-fatigue")e("summary").textContent="今日已用疲劳 "+t.fatigueUsed+"，重置后恢复至角色上限。";
const l=x();e("status").textContent=l||(gmLegacyMode()?"请保持目标角色在普通城镇中。":gmSaveText("重新进入角色后生效。","修改会写入存档，请在游戏中核对。")),e("submit").disabled=!!l}catch(t){a===g&&(e("status").textContent=t.message)}}y.querySelectorAll("[data-progress-action]").forEach(n=>n.onclick=()=>w(n.dataset.progressAction)),window.GmProgression={open:w},c.querySelector("form").onsubmit=async n=>{if(n.preventDefault(),!s||d||busy||e("submit").disabled||p.id!==selected?.id)return;if(x()){e("status").textContent=x();return}const r=o==="creature-effect"?{itemIds:[Number(e("effect").value)]}:o==="expertjob"?{job:Number(e("job").value),value:Number(e("job").value)?Number(e("sp").value):0}:o==="grow"?{value:Number(e("branch").value),slot:Number(e("awakening").value)}:["set-sp","set-tp","level","black-diamond","pvp-exp","pvp-rank"].includes(o)?{value:Number(e("sp").value)}:{};if(o==="black-diamond"&&(!Number.isInteger(r.value)||r.value<1||r.value>3650)||o==="level"&&(!Number.isInteger(r.value)||r.value<1||r.value>s.maximumLevel)||["expertjob","creature-effect"].includes(o)&&x())return;if(["set-sp","set-tp"].includes(o)){
if(o==="set-tp"&&window.GmLastStatus?.nativeEditing===true)r.bonus=true;
const t=o==="set-tp"?(gmLegacyMode()?s.maximumRemainingTp:s.maximumBonusTp):s.maximumRemainingSp;if(!Number.isInteger(r.value)||r.value<0||r.value>t){e("status").textContent=`请输入 0 至 ${t} 之间的整数。`,e("sp").reportValidity();return}const l=o==="set-tp"?(gmLegacyMode()?s.minimumRemainingTp:s.minimumBonusTp):s.minimumRemainingSp;if(r.value<l){e("status").textContent=`保留另一页配点或现有定制至少需要 ${l} 点，请先在游戏中调整方案。`;return}}const a=JSON.stringify([p.id,o,r,o==="complete-quests"?s.revision:null]);f.has(a)||f.set(a,{...r,revision:s.revision,requestId:crypto.randomUUID()}),d=!0,busy=!0,lock(),e("submit").disabled=!0,c.querySelectorAll("button,select,input").forEach(t=>t.disabled=!0);try{const t=await api(`characters/${p.id}/${o}`,f.get(a));f.delete(a),message(t.message),d=!1,c.close(),await refresh()}catch(t){t.confirmed&&t.httpStatus<500&&t.httpStatus!==408&&f.delete(a),e("status").textContent=t.message}finally{d=!1,busy=!1,lock(),c.querySelectorAll("button,select,input").forEach(t=>t.disabled=!1),e("submit").disabled=!!x()}},lock()})();
