using System.Buffers.Binary; using System.IO.Compression; using Serve100.Protocol; using Serve100.Protocol.Native;
var d=File.ReadAllBytes(args[0]); int max=args.Length>1?int.Parse(args[1]):64;
var c2s=new MemoryStream(); var s2c=new MemoryStream(); var order=new List<(int dir,long pos)>();
int i=0; while(i<d.Length){int dr=d[i]; int l=BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(i+9)); i+=13; (dr==0?c2s:s2c).Write(d,i,l); i+=l;}
// interleave roughly: emit by frames per direction in capture order
var cs=c2s.ToArray(); var ss=s2c.ToArray();
List<byte[]> Frames(byte[] b,int h){var r=new List<byte[]>();int p=0;while(p+h<=b.Length){int n=BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p+3));if(n<h||p+n>b.Length)break;r.Add(b[p..(p+n)]);p+=n;}return r;}
var sf=Frames(ss,16); var cf=Frames(cs,13);
byte[] hello=sf[0]; var z=ChannelInfoCipher.Decrypt(hello.AsSpan(16));
var pb=new MemoryStream(); using(var zs=new ZLibStream(new MemoryStream(z),CompressionMode.Decompress)) zs.CopyTo(pb); var body=pb.ToArray();
byte[] mat=null; int k=4; ulong V(){ulong v=0;for(int s=0;;s+=7){byte b=body[k++];v|=(ulong)(b&127)<<s;if(b<128)return v;}}
while(k<body.Length){ulong key=V(); if((key&7)==0)V(); else {int n=(int)V(); if(key>>3==3)mat=body[k..(k+n)]; k+=n;}}
Console.WriteLine("material "+Convert.ToHexString(mat)); Console.WriteLine("hello "+Convert.ToHexString(body));
var disp=new Cn115CipherDispatch(mat);
string Dec(byte[] f,int h,bool s){ushort op=BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(1)); if(f.Length==h)return "";
  int bs=Cn115CipherDispatch.Slots[op%14].BlockSize; if((f.Length-h)%bs!=0)return "UNALIGNED "+Convert.ToHexString(f[h..]);
  var p=disp.Decrypt(op,f.AsSpan(h)); string crc="";
  if(!s){var t=(byte[])f.Clone();p.CopyTo(t,h);crc=PacketCodec.Checksum(t.AsSpan(11))==BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(7))?"crcOK ":"crcBAD ";}
  else if(f[15]==1){try{var o=new MemoryStream();using(var zs=new ZLibStream(new MemoryStream(p),CompressionMode.Decompress))zs.CopyTo(o);p=o.ToArray();crc="z ";}catch{crc="zFAIL ";}}
  return crc+p.Length+" "+Convert.ToHexString(p.AsSpan(0,Math.Min(max,p.Length)));}
string filt=args.Length>2?args[2]:null;
foreach(var f in cf){ushort op=BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(1)); if(filt==null||filt.Split(',').Contains(op.ToString())) Console.WriteLine($"C>S {f[0]}/{op} seq={BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(11))} {Dec(f,13,false)}");}
foreach(var f in sf.Skip(1)){ushort op=BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(1)); if(filt==null||filt.Split(',').Contains(op.ToString())) Console.WriteLine($"S>C {f[0]}/{op} {Dec(f,16,true)}");}
