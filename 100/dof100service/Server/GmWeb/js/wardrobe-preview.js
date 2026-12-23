"use strict";(()=>{function f(u,e){const i=u.reduce((t,n)=>t+n.delay,0);let a=i?e%i:0;for(const[t,n]of u.entries()){if(a<n.delay)return t;a-=n.delay}return 0}class c{constructor(e,i){this.canvas=e,this.status=i,this.buffer=document.createElement("canvas"),this.buffer.width=640,this.buffer.height=540,this.context=this.buffer.getContext("2d",{willReadFrequently:!0}),this.output=e.getContext("2d"),this.images=new Map,this.elapsed=0,this.playing=!matchMedia("(prefers-reduced-motion: reduce)").matches,this.flipped=!1,this.zoom=1,this.version=0;
        let last=0, frame=0;
        const visible=()=>e.isConnected&&!e.closest("[data-panel]").hidden&&!document.hidden;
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
        new ResizeObserver(()=>{this.paint();this.schedule()}).observe(e)
    }
    get playing(){return this.active}
    set playing(on){this.active=on;this.schedule?.()}update(e,i,a,t,n=!1){this.job=e,this.layers=i,this.aura=a,this.frames=t,this.version++,this.drawn="",this.bounds=null,n&&(this.elapsed=0,this.context.clearRect(0,0,this.buffer.width,this.buffer.height),this.paint()),this.status.textContent=t.length?"正在加载预览…":"",this.render(),this.schedule()}image(e){let i=this.images.get(e);return i?this.images.delete(e):i=new Promise(a=>{const t=new Image;t.onload=()=>a(t),t.onerror=()=>a(null),t.src=e}),this.images.set(e,i),this.images.size>96&&this.images.delete(this.images.keys().next().value),i}async render(){if(this.pending||!this.frames?.length)return;const e=this.frames[f(this.frames,this.elapsed)],i=(this.aura?.effects||[]).map((s,r)=>({order:s.front?9e3:-9e3,index:r,frame:f(s.frames,this.elapsed)})),a=[this.version,e.index,...i.map(s=>s.frame)].join(":");if(a===this.drawn)return;const t="/api/wardrobe/"+this.job,n=[...this.layers.map(s=>({...s,url:t+"/frame?"+new URLSearchParams({part:s.part,variation:s.variation,palette:s.palette,layer:s.name,frame:e.index})})),...i.map(s=>({order:s.order,selected:!0,url:`${t}/effects/${this.aura.id}/${s.index}/${s.frame}`}))].sort((s,r)=>s.order-r.order),d=this.version;this.pending=!0;try{const s=await Promise.all(n.map(o=>this.image(o.url)));if(d!==this.version)return;const{width:r,height:h}=this.buffer;this.context.clearRect(0,0,r,h),s.forEach(o=>{o&&this.context.drawImage(o,(r-o.width)/2,(h-o.height)/2)}),this.drawn=a,this.bounds||=this.measure(),this.status.textContent=this.bounds?s.some((o,l)=>!o&&n[l].selected)?"部分试穿图层缺少本机资源":"":"本机缺少当前动作的图像资源",this.paint()}finally{this.pending=!1;if(d!==this.version)this.render()}}measure(){const{width:e,height:i}=this.buffer,{data:a}=this.context.getImageData(0,0,e,i);let t=e,n=0,d=i,s=0;for(let r=0;r<i;r++)for(let h=0;h<e;h++)a[(r*e+h)*4+3]<12||(t=Math.min(t,h),n=Math.max(n,h+1),d=Math.min(d,r),s=Math.max(s,r+1));return n>t?{left:t,right:n,top:d,bottom:s}:null}paint(){const e=Math.min(2,devicePixelRatio),i=Math.round(this.canvas.clientWidth*e),a=Math.round(this.canvas.clientHeight*e);if(!i||!a)return;this.canvas.width!==i&&(this.canvas.width=i),this.canvas.height!==a&&(this.canvas.height=a),this.output.clearRect(0,0,i,a);const t=this.bounds;if(!t)return;const n=Math.min(i/(t.right-t.left+48),a/(t.bottom-t.top+64),4*e)*this.zoom;this.output.save(),this.output.imageSmoothingEnabled=!1,this.output.translate(i/2,a/2),this.output.scale(this.flipped?-n:n,n),this.output.drawImage(this.buffer,-(t.left+t.right)/2,-(t.top+t.bottom)/2),this.output.restore()}}window.WardrobePreview=c})();
