"use strict";
// 仅运行在本机 Worker 内。不接收服务器文件名或磁盘路径，不访问网络。
// 沿用 ItemIconService 的 NPK 目录格式。只打开该图对应的几个分包，不遍历整个客户端。
importScripts("local-img.js","local-cache.js");
const cache=self.GmPngCache;
let source=null;
const memo=(map,key,max,create)=>{
    const value=map.has(key)?map.get(key):create();
    map.delete(key);
    map.set(key,value);
    if(map.size>max)map.delete(map.keys().next().value);
    return value;
};
const ascii=new TextDecoder("ascii");
const nameFormat=new TextEncoder().encode("puchikon@neople dungeon and fighter "+"DNF".repeat(74));
async function directory(folder,name) {
    let file=folder.files.get(name);
    if(!file&&folder.handle){
        try{
            const h=await folder.handle.getFileHandle(name+".NPK");
            file=await h.getFile();
        }catch(e){if(e.name!=="NotFoundError")throw e;}
    }
    if(!file||file.size<20)return null;
    const header=new DataView(await file.slice(0,20).arrayBuffer());
    if(ascii.decode(new Uint8Array(header.buffer,0,15))!=="NeoplePack_Bill")return null;
    const count=header.getUint32(16,true), end=20+264*count;
    if(!count||count>100000||end>file.size)return null;
    const bytes=new Uint8Array(await file.slice(20,end).arrayBuffer());
    const view=new DataView(bytes.buffer),entries=new Map();
    for(let i=0;i<bytes.length;i+=264){
        const start=view.getUint32(i,true),size=view.getUint32(i+4,true);
        if(start<end||size<32||start+size>file.size)continue;
        const field=bytes.subarray(i+8,i+264);
        let n=0;
        while(n<field.length&&(field[n]^=nameFormat[n]))n++;
        const path=ascii.decode(field.subarray(0,n)).toLowerCase().replaceAll("\\","/").replace(/^sprite\//,"");
        if(path.endsWith(".img")&&!entries.has(path))entries.set(path,[start,size]);
    }
    return entries.size?{entries,file,stamp:[name,file.size,file.lastModified].join(":")}:null;
}
function pack(folder,name){
    return memo(folder.packs,name,32,()=>directory(folder,name));
}
async function connect({handle,files}){
    const next={handle,files:new Map(),packs:new Map(),imgs:new Map(),pending:new Map(),hits:0,decoded:0};
    for(const file of files||[])next.files.set(file.name.slice(0,-4).toLowerCase(),file);
    if(!await pack(next,"sprite_item"))throw Error("未找到有效的 sprite_item.NPK，请选择同版本的 ImagePacks2。");
    source=next;
    await cache.remember(handle||null);
    return true;
}
async function findImage(folder,path){
    const segments=path.split("/");
    segments.pop();
    while(segments.length){
        const name="sprite_"+segments.join("_");
        const table=await pack(folder,name);
        const row=table?.entries.get(path);
        if(row){
            const [start,size]=row;
            return {blob:table.file.slice(start,start+size),key:table.stamp+":"+start+":"+size};
        }
        segments.pop();
    }
    return null;
}
async function render(folder,{path,index,palette=0}){
    if(!folder||typeof path!=="string"||path.length>256||!Number.isInteger(index)||index<0||index>100000||
        !Number.isInteger(palette)||palette<0||palette>255)return null;
    path=path.toLowerCase().replace(/^sprite\//,"");
    if(!/^(?:[a-z0-9_. -]+\/){1,12}[a-z0-9_. -]+\.img$/.test(path)||path.includes(".."))return null;
    const entry=await memo(folder.imgs,path,48,()=>findImage(folder,path));
    if(!entry||source!==folder)return null;
    const key=[entry.key,index,palette].join(":");
    if(folder.pending.has(key))return folder.pending.get(key);
    const request=(async()=>{
        const saved=await cache.get(key);
        if(saved){folder.hits++;return saved;}
        const blob=await self.gmDecodeImg(entry.blob,index,palette);
        if(folder!==source)return null;
        folder.decoded++;
        await cache.put(key,blob);
        return blob;
    })();
    folder.pending.set(key,request);
    try{return await request;}finally{folder.pending.delete(key);}
}
// 大批量翻页时限制同时读取的分包数，防止一次性展开几百张图。
const queue=[];
let busy=0;
function run(){
    while(busy<5&&queue.length){
        const {folder,args,resolve,reject}=queue.shift();
        busy++;
        render(folder,args).then(resolve,reject).finally(()=>{busy--;run();});
    }
}
async function handle(action,args){
    switch(action){
        case "connect":return connect(args);
        case "reindex":
            await connect({handle:source.handle,files:[...source.files.values()]});
            await cache.clear();
            return "本机贴图索引已更新。";
        case "read":return new Promise((resolve,reject)=>{queue.push({folder:source,args,resolve,reject});run();});
        case "setLimit":return cache.setLimit(args);
        case "clear":return cache.clear();
        case "forget":source=null;return cache.remember(null);
        case "stats":return {...await cache.stats(),hits:source?.hits||0,decoded:source?.decoded||0};
        default:throw Error("未知的本机贴图操作");
    }
}
self.onmessage=async({data:{id,action,args}})=>{
    try{self.postMessage({id,result:await handle(action,args)});}
    catch(e){self.postMessage({id,error:String(e.message||e)});}
};
