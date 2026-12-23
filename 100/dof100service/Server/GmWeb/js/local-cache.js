// 浏览器本地缓存。目录句柄只存设置，图库只存已渲染的 PNG；缓存失败不影响本次贴图。
(() => {
    "use strict";
    const MB=1024*1024, initial=()=>({limit:128,bytes:0,count:0});
    let connection;
    function open(){
        return connection??=new Promise((resolve,reject)=>{
            const request=indexedDB.open("gm100-local-png",1);
            request.onupgradeneeded=()=>{
                const db=request.result;
                db.createObjectStore("settings");
                db.createObjectStore("png",{keyPath:"seq",autoIncrement:true})
                    .createIndex("key","key",{unique:true});
            };
            request.onerror=request.onblocked=reject;
            request.onsuccess=()=>{
                const db=request.result;
                db.onversionchange=db.onclose=()=>{db.close();connection=null;};
                resolve(db);
            };
        }).catch(()=>null);
    }
    function read(request){
        return new Promise((resolve,reject)=>{
            request.onsuccess=()=>resolve(request.result);
            request.onerror=()=>reject(request.error);
        });
    }
    async function run(mode,action,fallback){
        let tx;
        try{
            const db=await open();
            if(!db)return fallback;
            tx=db.transaction(["settings","png"],mode);
            const done=new Promise(resolve=>{
                tx.oncomplete=()=>resolve(true);
                tx.onabort=()=>resolve(false);
            });
            const result=await action(tx.objectStore("settings"),tx.objectStore("png"));
            if(await done)return result;
        }catch{
            try{tx?.abort();}catch{}
        }
        return fallback;
    }

    // 跨标签页共用同一读写事务：读最新限额、移除旧值、按插入顺序腾出空间、写图及计数。
    function change({limit,clear,key,blob}){
        return run("readwrite",async(settings,png)=>{
            const state=await read(settings.get("usage"))??initial();
            if(limit!==undefined)state.limit=limit;
            const budget=state.limit*MB;
            if(clear||!budget){
                if(blob)return;
                png.clear();
                state.bytes=state.count=0;
            }else{
                const size=blob?.size??0;
                if(size>budget)return;
                function remove(row){
                    png.delete(row.seq);
                    state.bytes-=row.blob.size;
                    state.count--;
                }
                if(blob){
                    const old=await read(png.index("key").get(key));
                    if(old)remove(old);
                }
                if(state.bytes+size>budget){
                    const request=png.openCursor();
                    let cursor=await read(request);
                    while(state.bytes+size>budget){
                        remove(cursor.value);
                        if(state.bytes+size<=budget)break;
                        cursor.continue();
                        cursor=await read(request);
                    }
                }
                if(blob){
                    png.add({key,blob});
                    state.bytes+=size;
                    state.count++;
                }
            }
            settings.put(state,"usage");
        });
    }
    self.GmPngCache={
        stats:()=>run("readonly",async settings=>({
            ...await read(settings.get("usage"))??initial(),
            handle:await read(settings.get("directory"))??null,available:true
        }),{...initial(),handle:null,available:false}),
        async setLimit(mb){if([0,32,128].includes(mb))await change({limit:mb});},
        clear:()=>change({clear:true}),
        remember:handle=>run("readwrite",settings=>{
            if(handle==null)settings.delete("directory");
            else settings.put(handle,"directory");
        }),
        get:key=>run("readonly",async(_,png)=>(await read(png.index("key").get(key)))?.blob??null,null),
        async put(key,blob){
            if(blob instanceof Blob&&blob.size>0&&blob.size<=128*MB&&(!blob.type||blob.type==="image/png"))
                await change({key,blob});
        }
    };
})();
