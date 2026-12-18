"""Portable recovery applier for the exact 2026-12-03 strongway/NPK V4 artifact.
Written 2026-12-04 from hash-matched original and V4 artifacts, not the missing original generator.
All paths come from command-line arguments. Provenance paths in the JSON are never executed.
Without --output this verifies entirely in memory. Output creation uses xb and refuses overwrite.
"""
from pathlib import Path
import argparse,base64,hashlib,json,struct
INPUT_PIN='3427e0b004bb398511c584560ae7ccb6ab351aac4ece5be1532fae1138103d97'
V3_PIN='58f57a0d39f67d4f0188d45d375cb67e435ddd5fd8cac9f49891af76fc1f4939'
OUTPUT_PIN='8add0e91a9c9e853cae484d9329e770aa6950304a47b98aede40462d93637a8f'
sha=lambda b:hashlib.sha256(b).hexdigest()
def require(test,msg):
 if not test:raise ValueError(msg)

def apply_delta(original,delta):
 require(delta['schema']=='recovered-exact-npk-delta-v1','Unexpected delta schema')
 require(delta['inputSha256']==INPUT_PIN and delta['outputSha256']==OUTPUT_PIN,'Unexpected delta contract')
 require(len(original)==delta['inputBytes']==2054759 and sha(original)==INPUT_PIN,'Original identity mismatch')
 require(original[:16]==b'NeoplePack_Bill\0','Unexpected NPK signature')
 end=20+struct.unpack_from('<I',original,16)[0]*264
 require(end==1340 and original[end:end+32]==hashlib.sha256(original[:end//17*17]).digest(),'Original checksum mismatch')
 ops=delta['operations'];require(isinstance(ops,list) and len(ops)==3,'Unexpected operation count')
 parts=[];position=0
 for number,op in enumerate(ops):
  at=op['sourceOffset'];length=op['sourceLength']
  require(type(at) is int and type(length) is int and 0<=position<=at<=at+length<=len(original),'Invalid or overlapping source range')
  require(sha(original[at:at+length])==op['sourceSha256'],f'Operation {number} source hash mismatch')
  replacement=base64.b64decode(op['replacementBase64'],validate=True)
  require(len(replacement)==op['replacementLength'] and sha(replacement)==op['replacementSha256'],f'Operation {number} replacement identity mismatch')
  parts.extend([original[position:at],replacement]);position=at+length
 parts.append(original[position:]);result=b''.join(parts)
 require(len(result)==delta['outputBytes']==2068196 and sha(result)==OUTPUT_PIN,'Final V4 identity mismatch')
 require(result[end:end+32]==hashlib.sha256(result[:end//17*17]).digest(),'Final checksum mismatch')
 v3=bytearray(result);v3[end:end+32]=original[end:end+32]
 require(sha(v3)==V3_PIN,'Historical V3 reconstruction mismatch')
 return result

def main():
 parser=argparse.ArgumentParser(description=__doc__)
 parser.add_argument('--original',required=True,type=Path,help='Read-only original NPK with pinned SHA256')
 parser.add_argument('--delta',required=True,type=Path,help='Small exact-delta JSON next to the tool or at another explicit path')
 parser.add_argument('--output',type=Path,help='Optional new NPK output; existing files are never overwritten')
 args=parser.parse_args();original=args.original.read_bytes();delta_bytes=args.delta.read_bytes();delta=json.loads(delta_bytes.decode('utf-8-sig'))
 result=apply_delta(original,delta);destination=None
 if args.output is not None:
  destination=args.output.resolve()
  require(destination not in (args.original.resolve(),args.delta.resolve()),'Output cannot equal original or delta')
  require(destination.suffix.lower()=='.npk','Output must use .NPK extension')
  destination.parent.mkdir(parents=True,exist_ok=True)
  with destination.open('xb') as stream:stream.write(result)
 print(json.dumps(dict(passed=True,provenance='Recovered exact delta extracted from hash-matched artifacts, not the missing 2026-12-03 original generator.',inputSha256=sha(original),deltaSha256=sha(delta_bytes),outputSha256=sha(result),outputBytes=len(result),operationsVerified=len(delta['operations']),verificationOnly=destination is None,outputWritten=destination is not None,outputPath=str(destination) if destination else None),ensure_ascii=False,indent=2))
if __name__=='__main__':main()
