import pathlib,struct,json,hashlib
r=pathlib.Path(__file__).resolve().parents[1];p=r/'build/ST.dll';data=p.read_bytes()
u16=lambda o:struct.unpack_from('<H',data,o)[0]
u32=lambda o:struct.unpack_from('<I',data,o)[0]
n=u32(0x3c);opt=n+24;sections=[]
for i in range(u16(n+6)):
 o=opt+u16(n+20)+i*40;sections.append((u32(o+12),u32(o+8),u32(o+20),u32(o+16)))
def raw(va):
 for a,v,o,s in sections:
  if a<=va<a+s:return o+va-a
 raise ValueError(hex(va))
def text(o):return data[o:data.index(0,o)].decode('ascii')
assert data[n:n+4]==b'PE\0\0' and u16(n+4)==0x14c and u16(opt)==0x10b
assert u16(n+22)&0x2000
exportRva=u32(opt+96);e=raw(exportRva);count=u32(e+24);names=raw(u32(e+32))
exports=[text(raw(u32(names+i*4))) for i in range(count)]
assert {'ST_Stop','ST_Status','ST_Version'}<=set(exports)
imports=[];imp=u32(opt+96+8)
if imp:
 o=raw(imp)
 while u32(o) or u32(o+12) or u32(o+16):imports.append(text(raw(u32(o+12))));o+=20
assert not any(x.lower().startswith(('libstdc++','libgcc','vcruntime','msvcp')) for x in imports)
report={'file':str(p),'bytes':len(data),'architecture':'PE32/i386 DLL','exports':exports,'imports':imports,'sha256':hashlib.sha256(data).hexdigest(),'assertions':'PASS PE32, DLL bit, required exports, no external GNU/C++/VC runtime DLL','note':'Static artifact verification only. Does not prove native gameplay calls or room-clear behavior.'}
(r/'build/pe-verification.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(report,ensure_ascii=False,indent=2))
