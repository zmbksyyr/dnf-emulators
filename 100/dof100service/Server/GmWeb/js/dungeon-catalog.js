"use strict";(()=>{const k=document.querySelector('section[data-panel="dungeon-rules"]');if(!k)return;const f=document.createElement("div");f.className="dungeon-catalog",f.innerHTML=`<form class="dungeon-catalog-filter">
      <label>搜索<input class="dungeon-query" placeholder="副本名称或 ID"></label>
      <label>分类<select class="dungeon-category"><option value="">全部</option><option value="ordinary">有普通迷宫</option>
        <option value="quest">纯任务迷宫</option><option value="random">随机子图入口</option>
        <option value="unknown">没有迷宫</option></select></label>
      <label class="dungeon-check"><input type="checkbox" class="dungeon-enterable"> 只看服务端能开的</label>
      <label class="dungeon-check"><input type="checkbox" class="dungeon-multi"> 只看多难度</label>
      <button type="button" class="secondary dungeon-reload">重新读取</button></form>
    <p class="hint dungeon-status" role="status">打开本页时读取。</p>
    <div class="catalog-table-scroll"><gm-grid id="dungeon-grid" data-seq-class="dungeon-index" data-expand data-fill-offset="335"
        data-widths="54|68|auto|146|130|160|140|112|126" class="gm-grid catalog-table dungeon-rows" data-headings="ID|副本|等级（最低 / 基准）|分类|DGN 难度开关|档案允许|入口状态|操作"></gm-grid></div>
    <div class="mail-manager-footer"></div>`,k.append(f);const o=n=>f.querySelector(n),c=50,q={ordinary:"有普通迷宫",quest:"纯任务迷宫",random:"随机子图入口",unknown:"没有迷宫"};let r=null,h=null,x=null,i=0,m=null;const l=window.GmUI.textEl,y=n=>n.length?n.map(t=>r.difficulties[t]??`难度 ${t}`).join("、"):"—";function M(){const n=o(".dungeon-query").value.trim().toLowerCase(),t=o(".dungeon-category").value,e=o(".dungeon-enterable").checked,s=o(".dungeon-multi").checked;return r.dungeons.filter(a=>(!n||String(a.id)===n||(a.name||"").toLowerCase().includes(n))&&(!t||a.category===t)&&(!e||a.enterable)&&(!s||a.supported.length>1))}function L(n){return n.special==="wisdom"?"智慧的引导（两档）":n.special==="endgame"?`终局（自带难度 ${y(n.endgameDifficulties)}）`:""}async function j(n,t){
    const catalog=r;
    t.textContent="正在读取细节…";
    try{
        if(!h){
            if(!x){
                const load=api("dungeon-difficulty/details")
                    .then(reply=>new Map(reply.details.map(detail=>[detail.id,detail])))
                    .finally(()=>{if(x===load)x=null});
                x=load;
            }
            const details=await x;
            if(catalog!==r||!t.isConnected)return;
            h=details;
        }
        const e=h.get(n.id);if(!e){t.textContent="细节里没有这个副本。";return}const s=l("dl",void 0,"dungeon-detail"),a=(d,g)=>{s.append(l("dt",d),l("dd",g))};if(e.prepared){
    a("迷宫",e.mazes.map(maze=>"#"+maze.index+" · "+maze.maps+" 张地图 · "+
        [maze.ordinary?"无任务关联":"",maze.questIds.length?"关联任务 "+maze.questIds.join("、"):""].filter(Boolean).join(" / ")).join("；"));
    a("入口编号",e.worldmaps.length?e.worldmaps.join("、"):"无普通入口映射，可能使用专用入口");
    if(e.namedMonsters.length)a("命名怪物编号",e.namedMonsters.join("、"));
    a("依据","本服已加载的战斗迷宫和入口目录，不代表当前角色已满足入场条件。");
    t.replaceChildren(s);
    return;
}
a("脚本",e.path),a("迷宫",e.mazes.length?e.mazes.map(d=>`#${d.index}：${d.questConnected?"任务 "+(d.questIds.join("、")||"（连接值为 0）"):"不带任务"}`).join("；"):n.category==="random"?"从子副本目录选图":"没有 [maze info]"),a("所在世界地图",e.worldmaps.length?e.worldmaps.map(d=>`#${d.id}${d.condition?`（${d.condition} ${d.questId??""}）`:""}`).join("、"):"没有世界地图入口"),a("指定难度",e.designated==null?"没有":r.difficulties[e.designated]??String(e.designated)),a("怪物难度表",e.bonusTable||e.difficultyRefusal||"—"),e.pendingFeatures.length&&a("未接功能",e.pendingFeatures.join("、")),e.namedMonsters.length&&a("命名怪物",e.namedMonsters.join("、")),a("依据",e.evidence.join(" ")),t.replaceChildren(s)}catch(e){t.textContent=e.notImplemented?`未实现：${e.message}`:e.message}}
const pager=GmUI.pager(o(".mail-manager-footer"),{
    label:"副本",prefix:"dungeon",size:c,always:true,onPage:offset=>{
        i=offset;
        renderPage();
        const scroll=o(".catalog-table-scroll");
        if(scroll.getBoundingClientRect().top<0)scroll.scrollIntoView({block:"start"});
    }
});
function renderPage(){
    const matches=M();
    if(i>=matches.length)i=Math.max(0,Math.floor((matches.length-1)/c)*c);
    const rows=matches.slice(i,i+c).map(entry=>{
        const row={};
        const state=l("span",entry.prepared?"已装载":entry.enterable?"可开":"不收",entry.enterable?void 0:"package-refused");
        if(!entry.enterable&&entry.refusal)state.title=entry.refusal;
        const declared=entry.prepared?String(entry.monsters):entry.declared.length
            ?y(entry.declared.map((value,pos)=>value?pos:-1).filter(pos=>pos>=0)):"未读到";
        const actions=l("div"),toggle=l("button","细节","secondary");
        toggle.type="button";
        toggle.setAttribute("aria-expanded","false");
        row.expand=()=>{
            const detail=l("div",void 0,"dungeon-detail-row");
            j(entry,detail);
            return detail;
        };
        toggle.onclick=()=>row.toggleExpand?.();
        row.expanded=open=>toggle.setAttribute("aria-expanded",String(open));
        actions.append(toggle);
        if((entry.prepared||entry.enterable&&!entry.special&&entry.supported.length>1)&&window.GmDungeonUnlock){
            const unlock=l("button",entry.prepared?"难度记录":"解锁","secondary");
            unlock.type="button";
            unlock.title=entry.prepared?"查看已装载难度与当前角色的原生通关记录":"给当前选中的角色补写通关记录，开到冒险 / 勇士 / 王者";
            unlock.onclick=()=>window.GmDungeonUnlock.open(entry);
            actions.append(" ",unlock);
        }
        row.cells=[
            {content:entry.id,className:"dungeon-id"},
            entry.name||"（无名称）",(entry.minimumLevel??"—")+" / "+(entry.basisLevel??"—"),
            q[entry.category]??entry.category,declared,
            [y(entry.supported),L(entry)].filter(value=>value&&value!=="—").join("；")||"—",
            state,actions
        ];
        return row;
    });
    o("#dungeon-grid").style.setProperty("--gm-row-offset",i);
    GmUI.setRows(o("#dungeon-grid"),rows);
    o(".catalog-table-scroll").scrollTo(0,0);
    pager.update(matches.length,i);
}
async function C(){return m||(m=(async()=>{const n=window.GmCapabilities;if(n?.loaded&&n.implemented("dungeon.difficulty-catalog")!==!0){o(".dungeon-status").textContent=`未实现：${n.note("dungeon.difficulty-catalog")||"服务端尚未提供副本难度目录"}`;return}o(".dungeon-status").textContent="正在读取副本目录…";try{r=await api("dungeon-difficulty/catalog");
h=x=null;i=0;
GmUI.setHeaders(o("#dungeon-grid"),["ID","副本","等级（最低 / 基准）","分类",
    ...(r.prepared?["怪物种类","装载难度","目录状态"]:["DGN 难度开关","档案允许","入口状态"]),"操作"]);
o(".dungeon-enterable").closest("label").hidden=!!r.prepared;
o(".dungeon-category").querySelectorAll('[value="random"],[value="unknown"]').forEach(option=>option.hidden=!!r.prepared);
k.querySelector(".mail-manager-heading").hidden=!!r.prepared;
renderPage();
o(".dungeon-status").textContent=r.prepared?"本服已装载 "+r.total+" 个战斗副本。显示可用迷宫的难度合集；实际入场仍受等级、任务、门票等条件限制。":`本版 ${r.total} 个副本，服务端可开 ${r.enterable} 个入口。“DGN 难度开关”为脚本声明；“档案允许”为服务端难度档案能开的档位，实际还要按本地解锁政策逐级通关；“不收”悬停看原因。`}catch(t){o(".dungeon-status").textContent=t.notImplemented?`未实现：${t.message}`:t.message}})().finally(()=>{m=null}),m)}
const delayedFilter = GmUI.debounce(applyFilters,120);
function applyFilters(){
    delayedFilter.cancel();
    i=0;
    if(r)renderPage();
}
o(".dungeon-query").oninput=delayedFilter;
for(const n of[".dungeon-category",".dungeon-enterable",".dungeon-multi"])o(n).addEventListener("change",applyFilters);
f.querySelector("form").addEventListener("submit",event=>{event.preventDefault();applyFilters()});
o(".dungeon-reload").onclick=C;
document.querySelector('[data-tab="dungeon-rules"]')?.addEventListener("click",()=>{r||C()})})();
