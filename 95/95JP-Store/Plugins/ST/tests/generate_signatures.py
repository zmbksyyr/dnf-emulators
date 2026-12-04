"""Generate exact EXE profiles and complete-function runtime signatures. Offline only."""
import argparse, json, struct, pathlib, hashlib
root=pathlib.Path(__file__).resolve().parents[1]
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--analysis-exe', required=True, type=pathlib.Path)
parser.add_argument('--client-exe', required=True, type=pathlib.Path)
args=parser.parse_args()
SOURCES=[('unpacked-analysis',args.analysis_exe,'f2b080dace6011957f6081edac9da3027bafd04a2c0a971c729e8bfb9835d209'),('client-copy',args.client_exe,'f0c0bae025f3d07b2bd34b9d131b35a5be756dfc096ee5da0beff6199d5847de')]
class PE:
 def __init__(self,path,expected):
  self.b=path.read_bytes();self.sha=hashlib.sha256(self.b).hexdigest();assert self.sha==expected, 'Unknown input EXE: '+str(path)
  b=self.b;u16=lambda o:struct.unpack_from('<H',b,o)[0];u32=lambda o:struct.unpack_from('<I',b,o)[0]
  n=u32(60);o=n+24;assert b[n:n+4]==b'PE\0\0' and u16(n+4)==0x14c and u16(o)==0x10b
  self.image=u32(o+56);self.base=u32(o+28);self.stamp=u32(n+8)
  self.sections=[struct.unpack_from('<IIII',b,o+u16(n+20)+40*i+8) for i in range(u16(n+6))]
  self.relocs=set();rr,rs=u32(o+136),u32(o+140)
  if rr and rs:
   at=self.raw(rr);end=at+rs
   while at<end:
    assert at+8<=end
    page,size=u32(at),u32(at+4);assert size>=8 and size%2==0 and at+size<=end
    for p in range(at+8,at+size,2):
     ent=u16(p);kind=ent>>12
     assert kind in (0,3), 'Unsupported relocation kind'
     if kind==3:self.relocs.add(page+(ent&4095))
    at+=size
 def raw(self,rva):
  for vs,va,rs,off in self.sections:
   if va<=rva<va+rs:return off+rva-va
  raise ValueError(hex(rva))
 def read(self,rva,size):
  p=self.raw(rva);assert self.raw(rva+size-1)==p+size-1
  return self.b[p:p+size]
pes=[PE(p,h) for _,p,h in SOURCES]
ranges=json.loads((root/'tests/fixtures/runtime-function-ranges.json').read_text()) + json.loads((root/'tests/fixtures/native-actor-ranges.json').read_text())
chunks=[]
for f in ranges:
 for i,(a,z) in enumerate(f['chunks']):chunks.append(('fn_'+f['requested'][2:]+'_'+str(i),int(a,16)-pes[0].base,int(z,16)-int(a,16)))
# Also check the exact field-reading instructions used to interpret gate flags.
chunks += [('GatePassGetter',0x2fcdb80-pes[0].base,7),('GateActiveGetter',0x2fcdb70-pes[0].base,7)]
lines=['#pragma once','#include "version_policy.hpp"']
arr=lambda b:','.join('0x%02x'%v for v in b)
for i,(name,rva,size) in enumerate(chunks):
 data=pes[0].read(rva,size)
 assert all(pe.read(rva,size)==data for pe in pes), 'Code differs: '+name
 lines.append('static constexpr unsigned char kCode%d[]={%s};'%(i,arr(data)))
for pi,pe in enumerate(pes):
 lines.append('static const Signature kSignatures%d[]={'%pi)
 for i,(name,rva,size) in enumerate(chunks):
  assert not any(rva-3<=x<rva for x in pe.relocs), 'Cross-boundary relocation'
  # Require the expected relocated value, not a wildcard. Reloc offsets are generated below.
  rel=[x-rva for x in sorted(pe.relocs) if rva<=x<rva+size]
  assert len(rel)<=256 and all(x+4<=size for x in rel)
  lines.append('{"%s",0x%x,kCode%d,%d,{%s},%d},'%(name,rva,i,size,','.join(str(x) for x in rel) or '0',len(rel)))
 lines.append('};')
lines.append('static const VersionProfile kProfiles[]={')
for i,(name,_,_) in enumerate(SOURCES):
 pe=pes[i];lines.append('{"%s",0x%x,0x%x,0x%x,"%s",kSignatures%d,sizeof(kSignatures%d)/sizeof(Signature)},'%(name,pe.image,pe.stamp,pe.base,pe.sha,i,i))
lines.append('};')
(root/'src/version_signatures.hpp').write_text('\n'.join(lines)+'\n',encoding='utf-8')
print('PASS: 2 pinned SHA256 profiles; %d complete chunks; relocation counts %s'%(len(chunks),[len(p.relocs) for p in pes]))
