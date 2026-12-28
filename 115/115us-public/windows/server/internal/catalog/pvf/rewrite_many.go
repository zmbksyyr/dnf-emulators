package pvf

import("bytes";"compress/zlib";"encoding/binary";"fmt";"os";"io";"sort")

// WriteEntryCopies preserves paths and pools and replaces existing entries in a new archive.
// Each affected chunk is compressed once, so large localization batches remain bounded.
func(a *Archive) WriteEntryCopies(output string, replacements map[string][]byte)error{
 if a==nil||a.readOnlyView||a.format!=FormatDFO20260901||len(replacements)==0{return fmt.Errorf("expanded current archive and replacements required")}
 return a.WriteEntryCopiesWithASCIISuffix(output,replacements,nil)
}
// WriteEntryCopiesWithASCIISuffix appends NUL-terminated ASCII literals without changing existing pool offsets.
func(a *Archive) WriteEntryCopiesWithASCIISuffix(output string,replacements map[string][]byte,suffix []byte)error{
 if a==nil||a.readOnlyView||a.format!=FormatDFO20260901||len(replacements)==0{return fmt.Errorf("expanded current archive required")};for _,b:=range suffix{if b>127{return fmt.Errorf("ASCII pool suffix required")}};if len(suffix)>0&&suffix[len(suffix)-1]!=0{return fmt.Errorf("terminated suffix required")};type change struct{index int;body []byte};byChunk:=map[int][]change{}
 for p,v:=range replacements{f,ok:=a.FindFile(p);if !ok{return fmt.Errorf("entry missing: %s",p)};if len(v)==0||len(v)>128<<20{return fmt.Errorf("invalid replacement: %s",p)};if (f.DataType==1&&(len(v)%5!=0||len(v)>1<<20))||(f.DataType==3&&len(v)%2!=0)||(f.DataType!=1&&f.DataType!=3){return fmt.Errorf("invalid data type: %s",p)};it:=a.items[f.Index];byChunk[it.chunkIndex]=append(byChunk[it.chunkIndex],change{f.Index,v})}
 records:=append([]byte(nil),a.data[headerSize:headerSize+len(a.items)*fileItemSize]...)
 chunks:=map[int][]byte{};sizes:=map[int]int{};totalDelta:=0
 for idx,cs:=range byChunk{sort.Slice(cs,func(i,j int)bool{return cs[i].index<cs[j].index});old,e:=a.chunk(idx);if e!=nil{return e};plain:=append([]byte(nil),old...);for _,c:=range cs{off:=len(plain);plain=append(plain,c.body...);binary.LittleEndian.PutUint32(records[c.index*fileItemSize+12:],uint32(off));binary.LittleEndian.PutUint32(records[c.index*fileItemSize+16:],uint32(len(c.body)))};if len(plain)>256<<20{return fmt.Errorf("chunk too large")};var buf bytes.Buffer;z,e:=zlib.NewWriterLevel(&buf,zlib.BestCompression);if e!=nil{return e};if _,e=z.Write(plain);e!=nil{return e};if e=z.Close();e!=nil{return e};packed:=buf.Bytes();decryptProtected("mAIn",packed);chunks[idx]=packed;sizes[idx]=len(plain);start:=0;if idx>0{start=a.groups[idx-1].compressedSize};totalDelta+=len(packed)-(a.groups[idx].compressedSize-start)}
 if int64(a.header.bodySize)+int64(totalDelta)<=0||int64(a.header.bodySize)+int64(totalDelta)>2147483647{return fmt.Errorf("body overflow")}
 middle:=a.data[headerSize+len(records):a.bodyOff-len(a.groups)*groupItemSize];nameSize:=a.header.nameSize;if len(suffix)>0{hashes:=middle[:a.header.hashSize];prefix:=middle[a.header.hashSize:a.header.hashSize+8];newA:=append(append([]byte{},a.strA...),suffix...);ea,e:=encodePStringBuffer(newA,"stAs",0xe7adf7ea);if e!=nil{return e};ew,e:=encodePStringBuffer(a.strW,"stWs",0xb8dea7ac);if e!=nil{return e};middle=append(append(append(append([]byte{},hashes...),prefix...),ea...),ew...);nameSize=8+len(ea)+len(ew)};header:=a.header.plain;binary.LittleEndian.PutUint32(header[44:],uint32(nameSize));binary.LittleEndian.PutUint32(header[32:],uint32(a.header.bodySize+totalDelta));decryptProtected("iNfO",header[:]);groups:=make([]byte,len(a.groups)*groupItemSize);delta:=0
 for idx,g:=range a.groups{start:=0;if idx>0{start=a.groups[idx-1].compressedSize};size:=g.originalSize;if v,ok:=chunks[idx];ok{delta+=len(v)-(g.compressedSize-start);size=sizes[idx]};binary.LittleEndian.PutUint32(groups[idx*8:],uint32(g.compressedSize+delta));binary.LittleEndian.PutUint32(groups[idx*8+4:],uint32(size))};decryptProtected("Gidx",groups)
 f,e:=os.OpenFile(output,os.O_CREATE|os.O_EXCL|os.O_WRONLY,0600);if e!=nil{return e};defer f.Close();_ = len(groups)
 for _,v:=range [][]byte{header[:],records,middle,groups}{if _,e=f.Write(v);e!=nil{return e}}
 start:=0;for idx,g:=range a.groups{v,ok:=chunks[idx];if !ok{v=a.data[a.bodyOff+start:a.bodyOff+g.compressedSize]};if _,e=io.Copy(f,bytes.NewReader(v));e!=nil{return e};start=g.compressedSize};if _,e=f.Write(a.data[a.bodyOff+start:]);e!=nil{return e};if e=f.Sync();e!=nil{return e};return f.Close()
}
