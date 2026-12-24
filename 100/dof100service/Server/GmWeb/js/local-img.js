// Worker-side counterpart of ItemIconService. The caller passes a single IMG
// Blob; all offsets below are relative to that Blob, never the containing file.
"use strict";
(()=>{
    const MiB=1024*1024;
    const maxPayload=32*MiB;
    const check=(ok,reason="数据不完整")=>{
        if(!ok)throw new RangeError("IMG "+reason);
    };
    const between=(value,min,max)=>Number.isSafeInteger(value)&&value>=min&&value<=max;
    const stride=format=>{
        check(between(format,14,16),"不支持该像素格式");
        return format===16?4:2;
    };
    const expand5=x=>(x<<3)|(x>>2);

    // Parse once while walking an animation. Compact offsets also bound the
    // memory cost of a long chain of linked frames.
    async function readDirectory(blob){
        check(blob instanceof Blob&&blob.size>=32,"文件头无效");
        const head=new DataView(await blob.slice(0,44).arrayBuffer());
        const header=i=>head.getUint32(i,true);
        const magic="Neople Img File\0";
        for(let i=0;i<magic.length;i++)check(head.getUint8(i)===magic.charCodeAt(i),"标识不匹配");
        const length=header(16),version=header(24),count=header(28);
        check(header(20)===0&&[2,4,5,6].includes(version)&&between(count,1,100000),"不支持该版本或帧数");
        const v5=version===5;
        let limit;
        if(v5){
            check(blob.size>=44&&header(32)<=10000&&header(40)<=65536,"图集表无效");
            limit=44+4*header(40)+28*header(32)+68*count;
        }else{
            check(between(length,8*count,36*count),"帧索引长度无效");
            limit=32+length;
            if(version===4)limit+=1028;
            if(version===6){
                check(blob.size>=36&&header(32)<=256,"调色板数量无效");
                limit+=4+1028*header(32);
            }
        }
        const data=new DataView(await blob.slice(0,limit).arrayBuffer());
        const word=i=>data.getInt32(i,true);
        const palettes=[],textures=[];
        let pos=32,bytes=0;
        const palette=max=>{
            const colors=word(pos);
            pos+=4;
            check(between(colors,0,max)&&pos+4*colors<=data.byteLength,"调色板越界");
            if(colors)palettes.push(new Uint8Array(data.buffer,pos,4*colors));
            pos+=4*colors;
        };
        if(v5){
            pos=40;
            palette(65536);
            for(let i=0;i<header(32);i++,pos+=28){
                const format=word(pos+4),size=word(pos+12),full=word(pos+16);
                const width=word(pos+20),height=word(pos+24);
                check(size>=0&&full>=0&&between(width,1,4096)&&between(height,1,4096),"图集尺寸无效");
                textures.push({format,size,full,width,height,offset:bytes});
                bytes+=size;
            }
        }else if(version===4)palette(256);
        else if(version===6){
            pos+=4;
            for(let i=0;i<header(32);i++)palette(256);
        }
        const start=pos,positions=new Uint32Array(count),offsets=new Float64Array(count);
        for(let i=0;i<count;i++){
            positions[i]=pos;
            const format=word(pos);
            if(format===17){pos+=8;continue;}
            const compression=word(pos+4),width=word(pos+8),height=word(pos+12),size=word(pos+16);
            check(size>=0&&between(width,0,4096)&&between(height,0,4096),"帧参数无效");
            offsets[i]=bytes;
            if(v5&&(format>=17||!size))pos+=32;
            else bytes+=!v5&&compression===5?width*height*stride(format):size;
            pos+=36;
        }
        check((v5||pos-start===length)&&pos<=data.byteLength&&pos+bytes<=blob.size,"帧表超出文件范围");
        return {blob,word,palettes,textures,positions,offsets,count,v5,base:pos};
    }

    async function payload(dir,entry,compressed,limit){
        const start=dir.base+entry.offset;
        check(between(entry.size,1,maxPayload)&&start+entry.size<=dir.blob.size,"像素块越界或过大");
        check(between(limit,1,maxPayload),"解压尺寸过大");
        const source=dir.blob.slice(start,start+entry.size);
        if(!compressed){
            check(entry.size<=limit,"像素块长度无效");
            return new Uint8Array(await source.arrayBuffer());
        }
        const reader=source.stream().pipeThrough(new DecompressionStream("deflate")).getReader();
        const output=new Uint8Array(limit);
        let used=0;
        try{
            while(true){
                const {value,done}=await reader.read();
                if(done)break;
                check(value.length<=limit-used,"解压数据超出声明尺寸");
                output.set(value,used);
                used+=value.length;
            }
        }catch(error){
            await reader.cancel().catch(()=>{});
            throw error;
        }finally{reader.releaseLock();}
        return output.subarray(0,used);
    }

    // DDS textures stay block-compressed in memory. Only expand blocks touched
    // by the visible rectangle, rather than allocating a full 4096² RGBA atlas.
    function ddsReader(raw,{format,width,height}){
        const type=({18:"DXT1",19:"DXT3",20:"DXT5"})[format];
        const tag=p=>String.fromCharCode(raw[p],raw[p+1],raw[p+2],raw[p+3]);
        const bytes=format===18?8:16,columns=Math.ceil(width/4);
        check(type&&raw.length>=128+columns*Math.ceil(height/4)*bytes&&tag(0)==="DDS "&&tag(84)===type,"DDS 纹理无效");
        const colors=new Uint8Array(16),alpha=new Uint8Array(8);
        const short=p=>raw[p]|(raw[p+1]<<8);
        function rgb565(color,i){
            const green=(color>>5)&63;
            colors[i]=expand5(color>>11);
            colors[i+1]=(green<<2)|(green>>4);
            colors[i+2]=expand5(color&31);
            colors[i+3]=255;
        }
        let last=-1;
        return (x,y,out,to)=>{
            const at=128+((y>>2)*columns+(x>>2))*bytes;
            const start=at+bytes-8;
            if(last!==at){
                last=at;
                const a=short(start),b=short(start+2);
                rgb565(a,0);
                rgb565(b,4);
                const three=format===18&&a<=b;
                for(let i=0;i<3;i++){
                    const c=colors[i],d=colors[i+4];
                    colors[i+8]=three?(c+d)/2:(2*c+d)/3;
                    colors[i+12]=three?0:(c+2*d)/3;
                }
                colors[11]=255;
                colors[15]=three?0:255;
                if(format===20){
                    const a0=alpha[0]=raw[at],a1=alpha[1]=raw[at+1],n=a0>a1?7:5;
                    for(let i=1;i<n;i++)alpha[i+1]=((n-i)*a0+i*a1)/n;
                    if(n===5){alpha[6]=0;alpha[7]=255;}
                }
            }
            const pixel=(y&3)*4+(x&3);
            const i=((raw[start+4+(pixel>>2)]>>((pixel&3)*2))&3)*4;
            out[to]=colors[i];out[to+1]=colors[i+1];out[to+2]=colors[i+2];
            if(format===19)out[to+3]=((raw[at+(pixel>>1)]>>((pixel&1)*4))&15)*17;
            else if(format===20){
                const bit=pixel*3;
                out[to+3]=alpha[(short(at+2+(bit>>3))>>(bit&7))&7];
            }else out[to+3]=colors[i+3];
        };
    }

    function pixels(raw,entry,palette,v5){
        const {width,height,format,compression}=entry;
        if(v5&&format>=18)return ddsReader(raw,entry);
        const count=width*height;
        const indexed=palette&&(v5?raw.length===count:format===14&&compression===6);
        const step=indexed?1:stride(format);
        check(raw.length===count*step,"像素数据长度无效");
        return (x,y,out,to)=>{
            const p=(y*width+x)*step;
            if(indexed){
                const i=v5?raw[p]*4:(raw[p]%(palette.length/4))*4;
                check(i<palette.length,"颜色索引越界");
                out[to]=palette[i];out[to+1]=palette[i+1];out[to+2]=palette[i+2];out[to+3]=palette[i+3];
            }else if(format===16){
                out[to]=raw[p+2];out[to+1]=raw[p+1];out[to+2]=raw[p];out[to+3]=raw[p+3];
            }else{
                const color=raw[p]|(raw[p+1]<<8);
                if(format===14){
                    out[to]=expand5((color>>10)&31);out[to+1]=expand5((color>>5)&31);
                    out[to+2]=expand5(color&31);out[to+3]=color&32768?255:0;
                }else{
                    out[to]=((color>>8)&15)*17;out[to+1]=((color>>4)&15)*17;
                    out[to+2]=(color&15)*17;out[to+3]=(color>>12)*17;
                }
            }
        };
    }

    async function decode(dir,index,paletteIndex){
        const {word,positions,count,v5,palettes}=dir;
        check(between(paletteIndex,0,Math.max(0,palettes.length-1)),"调色板编号无效");
        const palette=palettes[paletteIndex];
        let pos;
        for(let hops=0;;hops++){
            check(hops<count&&between(index,0,count-1),"帧引用无效");
            pos=positions[index];
            if(word(pos)!==17)break;
            index=word(pos+4);
        }
        const format=word(pos),compression=word(pos+4),size=word(pos+16);
        const x=word(pos+20),y=word(pos+24);
        let width=word(pos+8),height=word(pos+12),left=0,top=0,rotate=false,texture;
        if(v5&&(format>=17||!size)){
            texture=dir.textures[word(pos+44)];
            left=word(pos+48);top=word(pos+52);
            const right=word(pos+56),bottom=word(pos+60);
            rotate=word(pos+64)!==0;
            check(texture&&left>=0&&top>=0&&right>left&&bottom>top&&right<=texture.width&&bottom<=texture.height,"图集裁切范围无效");
            width=rotate?bottom-top:right-left;
            height=rotate?right-left:bottom-top;
        }
        const w=Math.max(word(pos+28),x+width),h=Math.max(word(pos+32),y+height);
        check([w,h,width,height].every(n=>between(n,1,1024)),"画布尺寸无效");
        let read;
        if(texture){
            if(!texture.read){
                const expected=texture.full||texture.size;
                const data=await payload(dir,texture,texture.full!==0,expected);
                check(data.length===expected,"图集长度无效");
                read=pixels(data,texture,palette,true);
                if(dir.lastTexture)delete dir.lastTexture.read;
                dir.lastTexture=texture;
                if(expected<=8*MiB)texture.read=read;
            }else read=texture.read;
        }else{
            check(v5||compression===5||compression===6,"不支持该压缩方式");
            const expected=width*height*(!v5&&palette&&format===14&&compression===6?1:stride(format));
            const entry={format,compression,width,height,offset:dir.offsets[index],size:!v5&&compression===5?expected:size};
            const data=await payload(dir,entry,compression===6||compression===7,expected);
            read=pixels(data,entry,palette,v5);
        }
        const image=new ImageData(w,h);
        for(let dy=Math.max(0,-y);dy<height;dy++){
            for(let dx=Math.max(0,-x);dx<width;dx++){
                read(left+(rotate?dy:dx),top+(rotate?dx:dy),image.data,((y+dy)*w+x+dx)*4);
            }
        }
        const canvas=new OffscreenCanvas(w,h);
        try{
            canvas.getContext("2d").putImageData(image,0,0);
            return await canvas.convertToBlob({type:"image/png"});
        }finally{canvas.width=canvas.height=1;}
    }

    // Serialise allocations even if the caller submits a whole page in parallel.
    // A failed frame must not poison subsequent requests.
    let current,queue=Promise.resolve();
    self.gmDecodeImg=(blob,frameIndex,paletteIndex=0)=>{
        const result=queue.then(async()=>{
            if(current?.blob!==blob)current=await readDirectory(blob);
            return decode(current,frameIndex,paletteIndex);
        });
        queue=result.then(()=>{},()=>{});
        return result;
    };
})();
