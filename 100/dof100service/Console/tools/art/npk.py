"""只读解析客户端 NPK/IMG（v1 v2 v4 v5 v6），供效果图取素材。"""
import io,struct,zlib,mmap
from PIL import Image
K=(b'puchikon@neople dungeon and fighter '+b'DNF'*80)[:255]+b'\0'
def names(path):
    f=open(path,'rb');f.seek(16);n,=struct.unpack('<i',f.read(4));o=[]
    for _ in range(n):
        a,s=struct.unpack('<ii',f.read(8));o.append((bytes(x^y for x,y in zip(f.read(256),K)).split(b'\0')[0].decode('latin1'),a,s))
    return o
def raw(path,name):
    for n,a,s in names(path):
        if n==name:
            f=open(path,'rb');f.seek(a);return f.read(s)
class Img:
    def __init__(s,b):
        p=16 if b[:15]==b'Neople Img File' else 18+2
        if p!=16: raise ValueError('v1 old')
        isz,_,s.v,cnt=struct.unpack_from('<4i',b,16);p=32;s.pal=[];dds=[]
        def pal(p):
            n,=struct.unpack_from('<i',b,p);return [tuple(b[p+4+i*4:p+8+i*4]) for i in range(n)],p+4+n*4
        if s.v==5:
            nd,_l=struct.unpack_from('<2i',b,p);p+=8;s.pal,p=pal(p)
            for _ in range(nd): dds.append(struct.unpack_from('<7i',b,p));p+=28
        elif s.v==4: s.pal,p=pal(p)
        elif s.v==6:
            k,=struct.unpack_from('<i',b,p);p+=4
            for i in range(k):
                q,p=pal(p);s.pal=s.pal or q
        s.f=[]
        for _ in range(cnt):
            t,=struct.unpack_from('<i',b,p)
            if t==0x11: s.f.append(struct.unpack_from('<i',b,p+4)[0]);p+=8;continue
            e=list(struct.unpack_from('<9i',b,p));p+=36
            if s.v==5 and not(t<0x11 and e[4]!=0): e+=struct.unpack_from('<7i',b,p);p+=28
            s.f.append(e)
        s.dds=[]
        for d in dds: s.dds.append(b[p:p+d[3]]);p+=d[3]
        s.d={}
        for i,e in enumerate(s.f):
            if isinstance(e,int) or len(e)>9: continue
            t,c,w,h,z=e[:5];n=z if c!=5 else w*h*(4 if t==0x10 else 2)
            if c==5 and s.v in(4,5,6) and t==0x0e: n=w*h
            s.d[i]=b[p:p+n];p+=n
        s.cache={}
    def __len__(s): return len(s.f)
    def size(s,i):
        e=s.f[i];return s.size(e) if isinstance(e,int) else (e[2],e[3])
    def __call__(s,i):
        e=s.f[i]
        if isinstance(e,int): return s(e)
        if len(e)>9:
            _,k,l,u,r,d,rot=e[9:]
            if k not in s.cache: s.cache[k]=Image.open(io.BytesIO(zlib.decompress(s.dds[k]))).convert('RGBA')
            m=s.cache[k].crop((l,u,r,d));return m.transpose(Image.ROTATE_90) if rot else m
        t,c,w,h,z=e[:5];x=s.d[i]
        if c!=5: x=zlib.decompress(x)
        if s.v in(4,5,6) and t==0x0e and len(x)==w*h:
            return Image.frombytes('RGBA',(w,h),b''.join(bytes(s.pal[q]) if q<len(s.pal) else b'\0\0\0\0' for q in x))
        if t==0x10: return Image.frombytes('RGBA',(w,h),x[:w*h*4],'raw','BGRA')
        o=bytearray()
        for v in struct.unpack('<%dH'%(w*h),x[:w*h*2]):
            o+=bytes(((v>>10&31)*255//31,(v>>5&31)*255//31,(v&31)*255//31,255*(v>>15))) if t==0x0e else bytes(((v>>8&15)*17,(v>>4&15)*17,(v&15)*17,(v>>12)*17))
        return Image.frombytes('RGBA',(w,h),bytes(o))
