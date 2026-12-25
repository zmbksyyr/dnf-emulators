// 两个存档目标共用当前网页。副本会话由本机组件生成，旧标签不能向新副本发写请求。
(() => {
    "use strict";
    const ref = document.querySelector('meta[name="gm-copy"]')?.content;
    const active = !!ref && ref !== "manage";
    const workspace = "http://127.0.0.1:5701";
    const pages = ["overview","stackables","quests","market","drop-rates","mail","cargo","wardrobe",
        "equip-options","dungeon-rules","raid-progress","weiyang","mercenary","wedding","guild-hall","event-center"];
    const page = id => pages.includes(id) ? id : "overview";
    const pageKey = () => page(location.hash.slice(1));
    const local = ["localhost","127.0.0.1"].includes(location.hostname);
    function open(tab) {
        if (window.GmOperationActivity?.pending()) return message("请等待当前操作完成。","warning");
        if (!local) return message("存档副本需要从本机控制台打开。","warning");
        const dest = new URL("/gm-copy",workspace);
        dest.hash = page(tab);
        if (tab === "stackables") {
            const kind = document.getElementById("send-type")?.value;
            if (kind) dest.searchParams.set("type",kind);
        }
        location.assign(dest.href);
    }
    window.GmCopy = Object.freeze({active, open, id:active ? ref : "", headers:active ? {"X-GM-Copy":ref} : {}});
    if (ref) document.documentElement.dataset.gmCopy = active ? "editing" : "manage";
    const el = (tag, text, cls) => {
        const n=document.createElement(tag);
        n.textContent=text;
        if(cls)n.className=cls;
        return n;
    };
    function button(text, fn, cls="secondary") {
        const b=el("button",text,cls);
        b.type="button"; b.onclick=fn;
        return b;
    }
    async function request(cmd, id) {
        const result=await fetch("/gm-copy/"+cmd, cmd==="state" ? {cache:"no-store"} : {
            method:"POST",headers:{"Content-Type":"application/json","X-GM-Request":"1","X-GM-Copy":id,
                ...(cmd==="apply"?{"X-GM-Confirm":"replace-entire-database"}:{})}, body:"{}"
        });
        const data=await result.json();
        if(!result.ok) throw Error(data.error||"无法读取存档副本状态。");
        return data;
    }
    function manage() {
        const main=el("main","","copy-panel");
        main.innerHTML='<header>阿拉德管理局　/　存档管理</header><h1>整库副本</h1>'+
            '<p>复制当前服务器的全部账号和角色，使用同一套 GM 工具编辑。只保存副本不会改动本服。</p>'+
            '<section><strong></strong><p role="status"></p></section><div class="copy-actions"></div>'+
            '<p class="copy-note">写回会替换本服整库。请先停服，编辑期间原库有变化时不可覆盖。</p>';
        document.body.append(main);
        const state=main.querySelector("strong"), note=main.querySelector('[role="status"]'), actions=main.querySelector(".copy-actions");
        const names={idle:"尚未创建副本",starting:"正在准备副本",editing:"编辑中 · 未写回本服",saving:"保存中",
            applying:"正在校验并写回",saved:"副本已保存 · 未写回",applied:"已写回本服",failed:"副本启动失败","save-error":"保存未完成"};
        let version=0, timer;
        const edit=()=>location.assign("/"+location.search+"#"+pageKey());
        async function run(cmd="state",id="") {
            if(cmd==="apply"&&!confirm("确定用已编辑的整份副本替换本服全部账号和角色？系统会先校验原库并备份。"))return;
            clearTimeout(timer);
            const current=++version;
            if (cmd!=="state") {
                actions.querySelectorAll("button").forEach(b=>b.disabled=true);
                note.textContent="正在处理…";
            }
            try {
                const info=await request(cmd,id);
                if(version!==current)return;
                const p=info.phase;
                state.textContent=names[p]+(info.archive?"　"+info.archive:"");
                note.textContent=info.message||"可在副本内操作交易市场、任务标记、外观卡和专用栏位。";
                if(note.textContent.includes("Client identity differs"))
                    note.textContent="本机组件未能核对游戏客户端身份。请在控制台正常退出游戏，核对已安装的客户端目录后重试。原库未修改。";
                actions.replaceChildren();
                const option=(label,action,primary=false)=>{
                    const b=button(label,typeof action==="function"?action:()=>run(action,info.id),primary?"primary":"secondary");
                    actions.append(b);return b;
                };
                if(["starting","saving","applying"].includes(p)) {
                    timer=setTimeout(()=>run(),1200);
                    return;
                }
                if(p==="editing") {
                    if(cmd==="start")return edit();
                    option("继续编辑",edit,true);
                }
                if(["editing","save-error"].includes(p))option("只保存副本","save");
                if(["editing","saved"].includes(p)){
                    const write=option(info.canApply?"写回本服…":"写回需停服","apply");
                    write.disabled=!info.canApply;
                    if(!info.canApply)option("重查停服状态",()=>run());
                }
                if(["idle","failed","saved","applied"].includes(p))option(p==="failed"?"重新创建":"创建副本并编辑","start",p!=="saved");
                if(info.archive)option("存档与操作记录","files");
                if(!info.canApply)option("返回本服",()=>location.assign(info.live+"#"+pageKey()));
            } catch(e) {
                note.textContent=e.message;
                actions.replaceChildren(button("重新读取状态",()=>run()));
            }
        }
        run();
    }
    function setup(){
        if(ref==="manage")return manage();
        const art=document.querySelector("#gm-art-dialog");
        if(art && local){
            const note=el("p","专用图标索引 · 本服待接入","copy-resource-note");
            art.append(note);
            const renew=button(active?"重新检查资源索引":"资源索引重建 · 仅副本",async()=>{
                if(!active)return open("overview");
                renew.disabled=true;
                try { await api("resource-progress/retry",{}); note.textContent="已提交资源索引检查。"; }
                catch(e){note.textContent=e.message;}
                finally{renew.disabled=false;}
            });
            art.append(renew);
            if(active)note.textContent="副本客户端资源";
            else document.addEventListener("dnf100:state-changed",()=>{note.hidden=window.GmCapabilities?.implemented("give.icon")===true;});
        }
        if(active) {
            const mark=button("副本 · 未写回",()=>open(pageKey()),"gm-copy-mark");
            mark.id="gm-copy-open";
            mark.title="保存副本、查看操作记录、写回或返回本服";
            document.querySelector(".header-actions").prepend(mark);
            document.title="【存档副本】"+document.title;
            const type=new URLSearchParams(location.search).get("type");
            if(pageKey()==="stackables"&&type){
                const filter=document.getElementById("send-equipment");
                document.getElementById("send-filter").click();
                filter.checked=true;
                filter.dispatchEvent(new Event("change",{bubbles:true}));
                const picker=document.getElementById("send-type");
                if([...picker.options].some(o=>o.value===type)){
                    picker.value=type;
                    picker.dispatchEvent(new Event("change",{bubbles:true}));
                }
            }
            return;
        }
        if(!local)return;
        const backup=document.querySelector("#gm-transfer-open");
        if(backup) {
            backup.textContent="存档管理";
            backup.title="角色备份、账号管理、整库副本与写回";
            const entry=button("整库副本 ↗",()=>open(pageKey()),"secondary gm-copy-entry");
            entry.id="gm-copy-open";
            document.querySelector("#gm-transfer nav").append(entry);
        }
        function pending(anchor,label,key,route) {
            const before=document.querySelector(anchor);
            if(!before)return;
            const b=button(label+" · 本服待接入 ↗",()=>open(route),"secondary gm-copy-entry");
            b.title="前往存档副本。此操作只对副本生效。";
            before.before(b);
            const sync=()=>{b.hidden=window.GmCapabilities?.implemented(key)===true;};
            document.addEventListener("dnf100:state-changed",sync);
            sync();
        }
        pending("#market-open-offer","上架 / 购买 / 取回","market.edit","market");
        pending("#qm-refresh","标记可交","quest.ready","quests");
    }
    if(document.readyState==="loading")document.addEventListener("DOMContentLoaded",setup,{once:true});
    else setup();
})();
