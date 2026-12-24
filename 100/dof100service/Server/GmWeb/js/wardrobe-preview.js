"use strict";
(()=>{
function frameAt(frames,elapsed){
    const duration=frames.reduce((sum,frame)=>sum+frame.delay,0);
    let time=duration?elapsed%duration:0;
    for(const [i,frame] of frames.entries()){
        if(time<frame.delay)return i;
        time-=frame.delay;
    }
    return 0;
}

// Base outfits use the grade-0 PVF garments for this client, not every atlas
// numbered 0000 (some of those are shop items). Each letter is one layer.
const orders={
    cap:{},hair:{a:2000,b:800,d:400},face:{b:100},
    neck:{a:1900,b:1000,c:2200,d:600,e:2793,x:1975},coat:{a:1800,b:900,c:2300,d:500},
    belt:{a:1700},pants:{a:1500,b:1300,d:1150},shoes:{a:1400,b:1200}
};
const outfits=[
    {hair:"a",coat:"a",pants:"ab",shoes:"ab"},
    {hair:"ab",coat:"ad",pants:"d",shoes:"ab"},
    {hair:"a",coat:"abc",pants:"ab",shoes:"ab"},
    {hair:"ab",coat:"abc",pants:"ad",shoes:"ab"},
    {hair:"a",coat:"ac",pants:"ab",shoes:"ab"},
    {hair:"ab",coat:"acd",pants:"a",shoes:"ab"},
    {hair:"ab",coat:"acd",pants:"a",shoes:"b"},
    {hair:"a",coat:"ad",pants:"ab",shoes:"b"},
    {hair:"ab",coat:"abcd",pants:"abd",shoes:"ab"},
    null,null,
    {hair:"abd",neck:"abcde",coat:"abcd",pants:"ad",shoes:"ab"},
    {hair:"abd",neck:"cx",coat:"abcd",pants:"a",shoes:"ab"},
    {hair:"a",coat:"ab",pants:"b",shoes:"ab"},
    {hair:"ab",coat:"abcd",pants:"ad",shoes:"ab"},
    {hair:"a",face:"b",coat:"abcd",pants:"ab",belt:"a",shoes:"ab"}
];
outfits[9]=outfits[0];
outfits[10]=outfits[3];

class WardrobePreview{
    static wornIds(rows){
        const now=Date.now()/1000;
        return rows.filter(row=>row.listType===3&&(row.kind==="Avatar"||(!row.kind&&row.slot>=0&&row.slot<=10))
            &&(!row.expiresAt||row.expiresAt>now)).map(row=>row.itemId);
    }
    static layers(job,equipped){
        const result=[],base=outfits[job]||{};
        for(const part of ["skin",...Object.keys(orders)]){
            const look=equipped.get(part)?.look;
            if(look){
                for(const layer of look.layers)result.push({...layer,part,variation:look.variation,palette:look.palette,selected:true});
            }else if(part==="skin"){
                result.push({part,name:"body",order:0,variation:job===9?10:0,palette:0});
            }else for(const suffix of base[part]||""){
                const order=orders[part][suffix];
                result.push({part,name:part+"_"+suffix,order,variation:0,palette:0});
            }
        }
        return result;
    }
    // Detached one-shot renderer: no observers, animation clock or fitting-room state.
    static async snapshot(job,equipped,index){
        const view=new WardrobePreview(null,{});
        view.job=job;
        view.layers=this.layers(job,equipped);
        view.frames=[{index,delay:1}];
        await view.render();
        if(!view.sprite)throw new Error("本机缺少角色图像");
        return view.sprite.image;
    }

    constructor(canvas,status){
        this.canvas=canvas;
        this.status=status;
        this.buffer=document.createElement("canvas");
        this.buffer.width=640;
        this.buffer.height=540;
        this.context=this.buffer.getContext("2d",{willReadFrequently:true});
        this.sprites=new Map();
        this.elapsed=0;
        this.flipped=false;
        this.zoom=1;
        this.version=0;
        if(!canvas)return;
        this.output=canvas.getContext("2d");
        this.active=!matchMedia("(prefers-reduced-motion: reduce)").matches;
        let last=0,frame=0;
        const visible=()=>canvas.isConnected&&!canvas.closest("[data-panel]")?.hidden&&!document.hidden;
        const tick=now=>{
            frame=0;
            if(!visible()||!this.playing)return;
            this.elapsed+=Math.min(100,now-last);
            last=now;
            this.render();
            this.schedule();
        };
        this.schedule=()=>{
            if(frame||!visible()||!this.playing||!(this.frames?.length>1||this.aura?.effects?.length))return;
            frame=requestAnimationFrame(tick);
        };
        document.addEventListener("visibilitychange",this.schedule);
        new ResizeObserver(()=>{this.paint();this.schedule()}).observe(canvas);
    }

    get playing(){return this.active}
    set playing(on){this.active=on;this.schedule()}

    update(job,layers,aura,frames,reset=false){
        this.job=job;
        this.layers=layers;
        this.aura=aura;
        this.frames=frames;
        this.version++;
        this.sprites.clear();
        this.drawn="";
        this.bounds=null;
        if(reset){
            this.elapsed=0;
            this.sprite=null;
            this.paint();
        }
        this.status.textContent=frames.length?"正在加载预览…":"";
        this.render();
        this.schedule();
    }

    image(url){
        return new Promise(resolve=>{
            const image=new Image();
            image.onload=()=>resolve(image);
            image.onerror=()=>resolve(null);
            if(!window.GmLocalAssets?.frame?.(image,url))image.src=url;
        });
    }

    async compose(index,effects,version){
        const base="/api/wardrobe/"+this.job;
        const layerUrl=layer=>base+"/frame?"+new URLSearchParams({
            part:layer.part,variation:layer.variation,palette:layer.palette,layer:layer.name,frame:index
        });
        const layers=this.layers.map(layer=>({...layer,url:layerUrl(layer)}));
        for(const effect of effects)layers.push({...effect,selected:true,
            url:base+"/effects/"+this.aura.id+"/"+effect.index+"/"+effect.frame});
        const images=await Promise.all(layers.map(layer=>this.image(layer.url)));
        if(version!==this.version)return null;
        const missing=layers.filter((layer,i)=>layer.selected&&!images[i]);
        // If a whole selected part has no usable local layer, keep its base garment.
        const fallback=WardrobePreview.layers(this.job,new Map()).filter(baseLayer=>
            missing.some(layer=>layer.part===baseLayer.part)&&!layers.some((layer,i)=>layer.part===baseLayer.part&&images[i]));
        if(fallback.length){
            layers.push(...fallback);
            images.push(...await Promise.all(fallback.map(layer=>this.image(layerUrl(layer)))));
            if(version!==this.version)return null;
        }
        if(!layers.some((layer,i)=>layer.part==="skin"&&images[i]))return null;
        const {width,height}=this.buffer;
        this.context.clearRect(0,0,width,height);
        layers.map((layer,i)=>({order:layer.order,image:images[i]})).sort((a,b)=>a.order-b.order)
            .forEach(({image})=>{
                if(image)this.context.drawImage(image,(width-image.width)/2,(height-image.height)/2);
            });
        const bounds=this.measure();
        if(!bounds)return null;
        // Cache cropped composites, not hundreds of transparent atlas canvases.
        const image=document.createElement("canvas");
        image.width=bounds.right-bounds.left+6;
        image.height=bounds.bottom-bounds.top+6;
        image.getContext("2d").drawImage(this.buffer,3-bounds.left,3-bounds.top);
        return {image,bounds,partial:missing.length>0};
    }

    async render(){
        if(this.pending||!this.frames?.length)return;
        const frame=this.frames[frameAt(this.frames,this.elapsed)];
        const effects=(this.aura?.effects||[]).map((effect,index)=>({
            order:effect.front?9000:-9000,index,frame:frameAt(effect.frames,this.elapsed)
        }));
        const key=[frame.index,...effects.map(effect=>effect.frame)].join(":");
        if(key===this.drawn)return;
        const version=this.version;
        this.pending=true;
        try{
            let sprite=this.sprites.get(key);
            if(!sprite){
                sprite=await this.compose(frame.index,effects,version);
                if(version!==this.version)return;
                if(sprite){
                    this.sprites.set(key,sprite);
                    if(this.sprites.size>40)this.sprites.delete(this.sprites.keys().next().value);
                }
            }
            this.drawn=key;
            this.sprite=sprite;
            if(sprite){
                const a=this.bounds||sprite.bounds,b=sprite.bounds;
                this.bounds={left:Math.min(a.left,b.left),right:Math.max(a.right,b.right),
                    top:Math.min(a.top,b.top),bottom:Math.max(a.bottom,b.bottom)};
            }
            this.status.textContent=!sprite?"本机缺少当前动作的图像资源":sprite.partial?"部分试穿图层缺少本机资源":"";
            this.paint();
        }finally{
            this.pending=false;
            if(version!==this.version)this.render();
        }
    }

    measure(){
        const {width,height}=this.buffer;
        const {data}=this.context.getImageData(0,0,width,height);
        let left=width,right=0,top=height,bottom=0;
        for(let y=0;y<height;y++)for(let x=0;x<width;x++){
            if(data[(y*width+x)*4+3]<12)continue;
            left=Math.min(left,x);
            right=Math.max(right,x+1);
            top=Math.min(top,y);
            bottom=Math.max(bottom,y+1);
        }
        return right>left?{left,right,top,bottom}:null;
    }

    paint(){
        if(!this.canvas)return;
        const ratio=Math.min(2,devicePixelRatio);
        const w=Math.round(this.canvas.clientWidth*ratio),h=Math.round(this.canvas.clientHeight*ratio);
        if(!w||!h)return;
        if(this.canvas.width!==w)this.canvas.width=w;
        if(this.canvas.height!==h)this.canvas.height=h;
        this.output.clearRect(0,0,w,h);
        const bounds=this.bounds;
        if(!bounds||!this.sprite)return;
        const scale=Math.min(w/(bounds.right-bounds.left+48),h/(bounds.bottom-bounds.top+64),4*ratio)*this.zoom;
        const {image,bounds:frame}=this.sprite;
        this.output.save();
        this.output.imageSmoothingEnabled=false;
        this.output.translate(w/2,h/2);
        this.output.scale(this.flipped?-scale:scale,scale);
        this.output.drawImage(image,frame.left-3-(bounds.left+bounds.right)/2,frame.top-3-(bounds.top+bounds.bottom)/2);
        this.output.restore();
    }
}

window.WardrobePreview=WardrobePreview;
})();
