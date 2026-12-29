"use strict";
// 图片来自浏览器本地目录。远端只提供 PVF 的逻辑图名和帧号，不接收本地路径或文件。
(()=>{
    const remote=!["127.0.0.1","localhost","[::1]"].includes(location.hostname);
    const key="gm100.local-art.v1";
    let enabled=remote, serverVersion="";
    try{enabled=(localStorage.getItem(key)??(remote?"1":"0"))==="1";}catch{}
    try{serverVersion=localStorage.getItem(key+".icons")||"";}catch{}
    let worker,serial=0,epoch=0,connected=false,skinRequest=null,settings,notice="";
    const waiting=new Map(), metadata=new Map(),pending=new Map(),inflight=new Map();
    const urls=new Map(),style=document.createElement("style");
    function ask(action,args){
        if(!worker){
            worker=new Worker("/js/local-packs.js");
            worker.onmessage=({data:{id,result,error}})=>{
                const reply=waiting.get(id);
                if(reply)error?reply.reject(Error(error)):reply.resolve(result);
                waiting.delete(id);
            };
            worker.onerror=()=>{
                for(const reply of waiting.values())reply.reject(Error("贴图组件加载失败，请刷新网页。"));
                waiting.clear();worker.terminate();worker=null;
            };
        }
        return new Promise((resolve,reject)=>{
            const id=++serial;
            waiting.set(id,{resolve,reject});
            try{worker.postMessage({id,action,args});}
            catch(err){waiting.delete(id);reject(err);}
        });
    }
    async function getFrames(query){
        const r=await fetch("/api/local-assets"+query);
        if(!r.ok)throw Error(r.status===404?"当前 GM 服务端未更新本机贴图接口。":"无法读取贴图目录，请稍后重试。");
        const frames=await r.json();
        if(!Array.isArray(frames))throw Error("本机贴图接口返回的数据不完整。");
        return frames;
    }
    // 同一轮 DOM 更新中的物品只发一次元数据请求，不为每个格子单独联机。
    async function flush(){
        const jobs=[...pending];pending.clear();
        for(let i=0;i<jobs.length;i+=128){
            const batch=jobs.slice(i,i+128);
            try{
                const frames=await getFrames("?ids="+batch.map(([id])=>id).join(","));
                const byId=new Map(frames.map(frame=>[frame.id,frame]));
                for(const [id,resolve] of batch)resolve(byId.get(id));
            }catch(e){
                for(const [id,resolve] of batch){metadata.delete(id);resolve(null);}
                note(e.message);
            }
        }
    }
    function coordinates(id){
        if(!metadata.has(id)){
            if(!pending.size)queueMicrotask(flush);
            metadata.set(id,new Promise(resolve=>pending.set(id,resolve)));
            if(metadata.size>4096)metadata.delete(metadata.keys().next().value);
        }
        return metadata.get(id);
    }
    function png(row){
        if(!row||!connected)return null;
        const k=[epoch,row.path,row.index,row.palette||0].join(":");
        if(!inflight.has(k))inflight.set(k,ask("read",row).finally(()=>inflight.delete(k)));
        return inflight.get(k);
    }
    // 只对已经可见的图标解码。加载完成立即释放 URL，贴图的跨页复用交给有上限的缓存。
    function assign(img,blob){
        if(!blob){img.dispatchEvent(new Event("error"));return;}
        const url=URL.createObjectURL(blob);
        function done(){
            URL.revokeObjectURL(url);
            img.removeEventListener("load",done);
            img.removeEventListener("error",done);
        }
        img.addEventListener("load",done);
        img.addEventListener("error",done);
        img.loading="eager"; // 已通过可见性检查，避免浏览器再次延迟加载而持有临时 URL。
        img.src=url;
    }
    async function paint(img){
        const id=Number(img.dataset.localItem),version=epoch;
        if(!id||!connected)return;
        let blob;
        try{
            const frame=await coordinates(id);
            if(version===epoch)blob=await png(frame);
        }catch{}
        if(version===epoch&&id===Number(img.dataset.localItem))assign(img,blob);
    }
    const visible=new IntersectionObserver(entries=>{
        for(const entry of entries)if(entry.isIntersecting){
            visible.unobserve(entry.target);
            paint(entry.target);
        }
    },{rootMargin:"160px"});
    function item(img,value){
        const id=Number(value);
        if(!Number.isSafeInteger(id)||id<=0)return false;
        img.dataset.localItem=String(id);
        if(!enabled&&serverVersion){img.src="/api/items/"+id+"/icon?v="+serverVersion;return true;}
        if(!enabled)return false;
        if(connected)visible.observe(img);
        return true;
    }
    const classes=["swordman","fighter","gunner","mage","priest","gunner","thief","fighter","mage","swordman","mage","swordman","knight","demoniclancer","priest","gunblader"];
    const jobs=["sm","ft","gn","mg","pr","gg","th","fm","mm","sm","mg","sg","kn","dl","pg","gb"];
    function frame(img,url){
        if(!enabled)return false;
        const {pathname,searchParams:q}=new URL(url,location.href);
        const match=pathname.match(/^\/api\/wardrobe\/(\d+)\/frame$/);
        if(!match)return false;
        const job=Number(match[1]),version=epoch;
        const [name,suffix=""]=(q.get("layer")||"").split(/_(.*)/);
        const group=[5,7,8,11,14].includes(job)?"atequipment":"equipment";
        const variant=String(Number(q.get("variation"))).padStart(2,"0"),palette=Number(q.get("palette"));
        const prefix="character/"+classes[job]+"/"+group+"/avatar/"+q.get("part")+"/"+jobs[job]+"_"+name+variant;
        const get=(tint,p)=>png({path:prefix+String(tint).padStart(2,"0")+suffix+".img",index:Number(q.get("frame")),palette:p});
        (async()=>{
            let blob;
            try{
                blob=await get(palette,0);
                if(!blob&&palette&&version===epoch)blob=await get(0,palette);
            }catch{}
            assign(img,version===epoch?blob:null);
        })();
        return true;
    }
    function skin(){
        if(!enabled)return false;
        if(!connected||skinRequest)return true;
        const version=epoch;
        if(!style.isConnected)document.head.append(style);
        skinRequest=(async()=>{
            const frames=await getFrames("/skin");
            const declarations=await Promise.all(frames.map(async row=>{
                if(!/^[a-z0-9-]+$/.test(row.name))return "";
                const blob=await png(row).catch(()=>null);
                if(!blob||version!==epoch)return "";
                const url=URL.createObjectURL(blob);
                urls.set(row.name,url);
                return "--dnf-"+row.name+":url("+url+");";
            }));
            if(version===epoch)style.textContent=".bag-window,.cargo-manager{"+declarations.join("")+"}";
        })().catch(e=>{if(version===epoch){skinRequest=null;note(e.message);}});
        return true;
    }
    function change(value){
        epoch++;
        enabled=connected=value;
        try{localStorage.setItem(key,value?"1":"0");}catch{}
        visible.disconnect();
        for(const url of urls.values())URL.revokeObjectURL(url);
        urls.clear();style.textContent="";skinRequest=null;
        document.querySelectorAll("img[data-local-item]").forEach(img=>{
            if(value){
                img.style.display="";
                visible.observe(img);
            }
            else img.src="/api/items/"+img.dataset.localItem+"/icon?v="+serverVersion;
        });
        document.dispatchEvent(new Event("gm:assets-changed"));
        note("");
    }
    window.GmLocalAssets={item,frame,skin,get enabled(){return enabled;}};

    const $=id=>document.getElementById("gm-art-"+id);
    function note(msg){
        notice=msg;
        if(!$("open"))return;
        $("open").dataset.state=connected?"ok":enabled?"pick":"default";
        $("open").textContent=enabled&&!connected?"选择客户端":"本机贴图";
        $("open").title=msg||(connected?"正在从本机 ImagePacks2 读取":"设置本机贴图来源");
        $("info").textContent=msg;
        $("source").textContent=connected?"本机 · ImagePacks2":enabled?"等待选择本机目录":"使用服务端贴图";
        $("choose").textContent=connected?"更换目录":"选择客户端目录";
        $("resume").hidden=connected||!settings?.handle;
        $("off").hidden=!enabled;
        $("reindex").textContent=enabled?"重新检查本机贴图":"重建服务端图标索引";
    }
    async function stats(){
        settings=await ask("stats");
        const {available,limit,bytes,count,hits}=settings;
        $("limit").value=String(available?limit:0);
        $("limit").disabled=!available;
        $("clear").disabled=!available||!count;
        $("usage").textContent=available?(bytes/1048576).toFixed(2)+" MB · "+count+" 张 · 本页命中 "+hits+" 次":"本浏览器不可用，仅读取原文件";
        $("meter").max=limit||1;
        $("meter").value=bytes/1048576;
        note(notice);
    }
    let selecting=false;
    async function connect(args){
        if(selecting)return;
        selecting=true;
        $("choose").disabled=true;
        try{
            note("正在检查本机资源与服务端目录…");
            await getFrames("/skin");
            await ask("connect",args);
            change(true);
            note("已连接。只在显示物品或预览时读取贴图。");
            await stats();
        }catch(e){note(e.message);}
        finally{selecting=false;$("choose").disabled=false;}
    }
    async function choose(useSaved){
        try{
            let handle;
            if(useSaved){
                handle=settings.handle;
                if(await handle.requestPermission({mode:"read"})!=="granted")return note("尚未授权读取，可重新选择目录。");
            }else if(window.showDirectoryPicker){
                handle=await window.showDirectoryPicker({id:"dnf100-art",mode:"read"});
                if(handle.name.toLowerCase()!=="imagepacks2")handle=await handle.getDirectoryHandle("ImagePacks2");
            }else{
                $("files").click();return;
            }
            await connect({handle});
        }catch(e){
            if(e.name!=="AbortError")note("未能打开 ImagePacks2，请选择包含此文件夹的客户端目录或直接选择它。");
        }
    }
    async function init(){
        const bar=document.getElementById("gm-work-tabs");
        if(!bar)return;
        const button=document.createElement("button");
        button.type="button";button.id="gm-art-open";
        button.setAttribute("aria-haspopup","dialog");
        bar.append(button);
        const dialog=$("dialog");
        const reindex=document.createElement("button");
        reindex.id="gm-art-reindex";reindex.type="button";reindex.className="secondary";
        $("off").after(reindex);
        reindex.onclick=async()=>{
            if(selecting)return;
            selecting=true;
            reindex.disabled=$("choose").disabled=$("off").disabled=true;
            try{
                if(enabled&&!connected)return note("请先选择客户端目录或恢复授权。");
                const message=enabled?await ask("reindex"):await window.GmRefreshServerIcons(note);
                if(!enabled){
                    serverVersion=String(Date.now());
                    try{localStorage.setItem(key+".icons",serverVersion);}catch{}
                }
                metadata.clear();
                change(enabled);
                note(message);
                if(enabled)await stats();
            }catch(e){note(e.message);}
            finally{selecting=false;reindex.disabled=$("choose").disabled=$("off").disabled=false;}
        };
        button.onclick=()=>{GmUI.openModal(dialog);stats().catch(e=>note(e.message));};
        $("choose").onclick=()=>choose(false);
        $("resume").onclick=()=>choose(true);
        $("off").onclick=async()=>{
            if(selecting)return;
            change(false);
            await ask("forget");await stats();
        };
        $("limit").onchange=async()=>{await ask("setLimit",Number($("limit").value));await stats();};
        $("clear").onclick=async()=>{await ask("clear");await stats();};
        $("files").onchange=()=>{
            const files=Array.from($("files").files).filter(f=>
                /^(?:[^/]+\/)?imagepacks2\/[^/]+\.npk$/i.test(f.webkitRelativePath)&&
                /^sprite_(item|interface2?|character_.+_avatar)(?:_.*)?\.npk$/i.test(f.name));
            $("files").value="";
            if(files.length)connect({files});
            else note("请选择客户端里的 ImagePacks2 文件夹。");
        };
        $("hint").textContent=window.showDirectoryPicker?
            "选择游戏目录或 ImagePacks2。仅保存读取授权，浏览器可能要求再次确认。":
            "请直接选择 ImagePacks2。浏览器可能显示“上传”字样，文件只在本页读取。刷新后需重新选择目录。";
        note("");
        if(!enabled)return;
        await stats();
        if(settings.handle&&await settings.handle.queryPermission({mode:"read"})==="granted")
            await connect({handle:settings.handle});
        else note(settings.handle?"请点「恢复授权」继续读取。":"请选择这台电脑上的游戏客户端。");
    }
    document.addEventListener("DOMContentLoaded",()=>init().catch(e=>note(e.message)),{once:true});
})();
