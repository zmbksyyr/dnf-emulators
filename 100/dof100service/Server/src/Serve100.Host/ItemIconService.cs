using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Serve100.Host;

/// <summary>
/// Reads item icons directly from the installed client's ImagePacks2 NPK/IMG
/// files. The lazy index and bounded frame cache also serve the fitting room.
/// </summary>
internal sealed class ItemIconService
{
    private const string NpkMagic="NeoplePack_Bill", ImgMagic="Neople Img File";
    private static readonly byte[] NameKey=Encoding.ASCII.GetBytes("puchikon@neople dungeon and fighter "+string.Concat(Enumerable.Repeat("DNF",74)));
    private readonly string _imagePacksPath;
    private readonly object _gate=new();
    private readonly Dictionary<IconKey,byte[]> _cache=new();
    private readonly Queue<IconKey> _cacheOrder=new();
    private readonly HashSet<IconKey> _missing=new();
    private Dictionary<string,List<NpkEntry>>? _entries;
    internal sealed record IndexStatus(string State,string Stage,int Completed=0,int Total=0);
    private volatile IndexStatus _status=new("idle","");
    internal IndexStatus Status=>_status;
    private Lazy<string> _skin;
    internal string InventorySkin=>_skin.Value;

    internal sealed record IconKey(string Path,int Index,int Palette,int X,int Y,int CanvasWidth,int CanvasHeight,bool LinearDodge);
    private sealed class NpkEntry(string path,uint offset,uint length)
    {
        public string Path {get;}=path; public uint Offset {get;}=offset; public uint Length {get;}=length;
    }
    private readonly record struct PaletteColor(byte Red,byte Green,byte Blue,byte Alpha);
    private sealed record IndexFrame(FrameMeta? Metadata,int? TargetIndex,long DataOffset);
    private sealed record FrameMeta(uint PixelFormat,uint Compression,int Width,int Height,int CompressedLength,
        int X,int Y,int CanvasWidth,int CanvasHeight);
    private sealed record Texture(int Version,uint PixelFormat,int Index,int Length,int FullLength,int Width,int Height);
    private sealed record V5TextureData(int Width,int Height,byte[] Rgba);
    private sealed record V5Frame(uint PixelFormat,uint Compression,int Width,int Height,int CompressedLength,
        int X,int Y,int CanvasWidth,int CanvasHeight,int? TargetIndex,int? TextureIndex,
        int Left,int Top,int Right,int Bottom,bool Rotate)
    {
        public V5Frame WithTarget(int target)=>this with {TargetIndex=target};
    }
    private readonly record struct Crop(int X,int Y,int CanvasWidth,int CanvasHeight,bool LinearDodge);

    private readonly string _diskCache;

    internal ItemIconService(string clientRoot,string diskCache="")
    {
        _skin=new(()=>GmInventorySkin.Build(this));
        _diskCache=diskCache;
        if(string.IsNullOrWhiteSpace(clientRoot)){_imagePacksPath="";return;}
        string full=Path.GetFullPath(clientRoot);
        _imagePacksPath=Path.GetFileName(full).Equals("ImagePacks2",StringComparison.OrdinalIgnoreCase)
            ?full:Path.Combine(full,"ImagePacks2");
    }

    private bool Available=>_imagePacksPath.Length>0&&Directory.Exists(_imagePacksPath);

    internal bool TryGetPng(string? iconPath,int iconIndex,out byte[] png)
    {
        png=[];
        if(!Available||!NormalizePath(iconPath,out string path)||iconIndex is <0 or >100000)return false;
        return Decode(new IconKey(path,iconIndex,0,0,0,0,0,false),out png);
    }

    internal bool TryLayer(string path,int frame,int palette,out byte[] png)
    {
        png=[];
        if(!Available||!NormalizePath(path,out string name)||frame is <0 or >500||palette is <0 or >99)return false;
        return Decode(new IconKey(name,frame,palette,0,0,0,0,false),out png);
    }

    private static bool NormalizePath(string? value,out string path)
    {
        path=(value??"").Replace('\\','/').Trim().TrimStart('/').ToLowerInvariant();
        return path.EndsWith(".img",StringComparison.Ordinal)&&!path.Contains("..",StringComparison.Ordinal)&&!path.Contains(':');
    }

    private bool Decode(IconKey key,out byte[] png)
    {
        png=[];
        lock(_gate)
        {
            if(_cache.TryGetValue(key,out byte[]? value)){png=value;return true;}
            if(_missing.Contains(key))return false;
            string? saved=DiskPath(key);
            if(saved!=null&&File.Exists(saved))
            {
                try{png=File.ReadAllBytes(saved);Remember(key,png);return true;}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
            }
            LoadIndex();
            if(_entries is null||!_entries.TryGetValue(key.Path,out var choices)){RememberMissing(key);return false;}
            foreach(var entry in choices)
            {
                try
                {
                    png=ReadEntry(entry,key.Index,key.Palette,null);
                    Remember(key,png);
                    Save(saved,png);
                    return true;
                }
                catch(Exception error) when(error is IOException or InvalidDataException or ArgumentOutOfRangeException or OverflowException){}
            }
            RememberMissing(key);
            return false;
        }
    }

    // 解出的图标落盘，重启后不必再扫描上万个 NPK。客户端资源目录有增删时换一套缓存。
    private string? DiskPath(IconKey key)
    {
        if(_diskCache.Length==0)return null;
        _stamp??=Math.Max(Directory.GetLastWriteTimeUtc(_imagePacksPath).Ticks,
            File.GetLastWriteTimeUtc(Path.Combine(_diskCache,"last-refresh")).Ticks).ToString("X");
        string name=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{key.Path}|{key.Index}|{key.Palette}")));
        return Path.Combine(_diskCache,_stamp,name[..2],name+".png");
    }
    private string? _stamp;
    private static void Save(string? path,byte[] png)
    {
        if(path is null)return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path+".tmp",png);
            File.Move(path+".tmp",path,true);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }
    /// <summary>后台先建好索引，避免第一次打开背包时等待。</summary>
    internal void Warm(){if(Available)lock(_gate)LoadIndex();}

    // 扫描期间继续使用旧索引。新目录可读后一起切换缓存，清除原先未找到的图标记录。
    internal async Task<IndexStatus> RefreshAsync()
    {
        lock(_gate)
        {
            if(_status.State=="building")return _status;
            if(!Available)return _status=new("failed","服务端未找到 ImagePacks2，请选择本机客户端目录。");
            _status=new("building","正在读取客户端分包目录");
        }
        try
        {
            var next=await Task.Run(()=>ReadIndex((done,total)=>_status=new("building","正在检查图标和装扮分包",done,total)));
            if(next.Count==0)return _status=new("failed","没有读到有效的图标分包，请检查客户端目录。");
            if(_diskCache.Length>0)
            {
                Directory.CreateDirectory(_diskCache);
                File.WriteAllText(Path.Combine(_diskCache,"last-refresh"),"");
            }
            lock(_gate)
            {
                _entries=next;
                _stamp=null;
                _cache.Clear();_cacheOrder.Clear();_missing.Clear();
                _skin=new(()=>GmInventorySkin.Build(this));
                return _status=_status with {State="complete",Stage=$"索引已更新，包含 {next.Count} 个图像路径。"};
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            return _status=new("failed","无法读取客户端分包或更新图标缓存，请检查目录权限。");
        }
    }

    private void Remember(IconKey key,byte[] png)
    {
        _cache[key]=png;_cacheOrder.Enqueue(key);
        while(_cacheOrder.Count>4096)_cache.Remove(_cacheOrder.Dequeue());
    }

    private void RememberMissing(IconKey key)
    {
        if(_missing.Count>512)_missing.Clear();
        _missing.Add(key);
    }

    private void LoadIndex()=>_entries??=ReadIndex();

    private Dictionary<string,List<NpkEntry>> ReadIndex(Action<int,int>? progress=null)
    {
        var entries=new Dictionary<string,List<NpkEntry>>(StringComparer.OrdinalIgnoreCase);
        var files=Directory.GetFiles(_imagePacksPath,"*.npk",SearchOption.TopDirectoryOnly);
        int indexCount=0;
        foreach(string file in files)
        {
            try
            {
                using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
                using var reader=new BinaryReader(stream,Encoding.ASCII,leaveOpen:true);
                if(!Encoding.ASCII.GetString(reader.ReadBytes(16)).TrimEnd('\0').Equals(NpkMagic,StringComparison.Ordinal))continue;
                int count=reader.ReadInt32();
                if(count<0||count>1000000||stream.Length<20L+(long)count*264L)continue;
                for(int index=0;index<count;index++)
                {
                    uint offset=reader.ReadUInt32(),length=reader.ReadUInt32();
                    string name=DecodeName(reader.ReadBytes(256));
                    if(name.Length==0||(long)offset+length>(long)stream.Length)continue;
                    var entry=new NpkEntry(file,offset,length);
                    Add(entries,name,entry);
                    if(name.StartsWith("sprite/",StringComparison.Ordinal))Add(entries,name["sprite/".Length..],entry);
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException){}
            finally{progress?.Invoke(++indexCount,files.Length);}
        }
        return entries;
        static void Add(Dictionary<string,List<NpkEntry>> rows,string path,NpkEntry entry)
        {
            if(!rows.TryGetValue(path,out var list))rows[path]=list=[];
            list.Add(entry);
        }
    }

    private static string DecodeName(byte[] value)
    {
        byte[] buffer=new byte[value.Length];
        for(int index=0;index<buffer.Length;index++)buffer[index]=(byte)(value[index]^NameKey[index]);
        int end=Array.IndexOf(buffer,(byte)0);
        return Encoding.ASCII.GetString(buffer,0,end<0?buffer.Length:end);
    }

    private static byte[] ReadEntry(NpkEntry entry,int frameIndex,int paletteIndex,Crop? crop)
    {
        using var stream=new FileStream(entry.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        stream.Position=entry.Offset;
        using var reader=new BinaryReader(stream,Encoding.ASCII,leaveOpen:true);
        if(!Encoding.ASCII.GetString(reader.ReadBytes(16)).TrimEnd('\0').Equals(ImgMagic,StringComparison.Ordinal))
            throw new InvalidDataException("NPK entry is not an IMG payload.");
        uint indexLength=reader.ReadUInt32(), reserved=reader.ReadUInt32(), version=reader.ReadUInt32(), frameCount=reader.ReadUInt32();
        if(version is not (2 or 4 or 5 or 6)||reserved!=0||frameCount==0||frameCount>100000||frameIndex>=frameCount)
            throw new InvalidDataException("Unsupported IMG frame index.");
        if(version==5)return ReadV5(reader,stream,entry,(int)frameCount,frameIndex,crop);
        var palettes=ReadPalettes(reader,version);
        if((paletteIndex!=0&&palettes.Count==0)||(paletteIndex>=palettes.Count&&palettes.Count>0))
            throw new InvalidDataException("IMG palette index is invalid.");
        PaletteColor[]? palette=palettes.Count==0?null:palettes[paletteIndex];
        long position=stream.Position;
        var frames=new IndexFrame[(int)frameCount];
        long dataOffset=0;
        for(int index=0;index<frameCount;index++)
        {
            uint pixel=reader.ReadUInt32();
            if(pixel==17)
            {
                frames[index]=new IndexFrame(null,reader.ReadInt32(),0);
                continue;
            }
            var meta=new FrameMeta(pixel,reader.ReadUInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),
                reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
            if(meta.CompressedLength<0)throw new InvalidDataException("IMG frame length is invalid.");
            frames[index]=new IndexFrame(meta,null,dataOffset);
            dataOffset+=FrameDataLength(meta);
        }
        if(stream.Position-position!=indexLength)throw new InvalidDataException("IMG frame index length is invalid.");
        var resolved=Resolve(frames,frameIndex);
        var frame=resolved.Metadata??throw new InvalidDataException("IMG linked frame has no metadata.");
        if(frame.Width<=0||frame.Height<=0||frame.Width>1024||frame.Height>1024)
            throw new InvalidDataException("IMG frame dimensions are invalid.");
        int length=FrameDataLength(frame);
        long start=position+indexLength+resolved.DataOffset;
        long end=(long)entry.Offset+entry.Length;
        if(start<entry.Offset||start+length>end)throw new InvalidDataException("IMG frame exceeds its NPK entry.");
        stream.Position=start;
        byte[] raw=reader.ReadBytes(length);
        if(raw.Length!=length)throw new EndOfStreamException("IMG frame is truncated.");
        return DecodeFrame(frame,raw,palette,crop);
    }

    private static int FrameDataLength(FrameMeta meta)
    {
        if(meta.Compression!=5)return meta.CompressedLength;
        int bytes=meta.PixelFormat switch {14 or 15=>2,16=>4,_=>throw new InvalidDataException("Unsupported IMG pixel format.")};
        return checked(meta.Width*meta.Height*bytes);
    }

    private static List<PaletteColor[]> ReadPalettes(BinaryReader reader,uint version)
    {
        var result=new List<PaletteColor[]>();
        if(version==2)return result;
        int tables=version==4?1:reader.ReadInt32();
        if(tables is <0 or >256)throw new InvalidDataException("IMG palette table count is invalid.");
        for(int table=0;table<tables;table++)
        {
            int count=reader.ReadInt32();
            if(count is <0 or >256)throw new InvalidDataException("IMG palette color count is invalid.");
            if(count==0)continue;
            var colors=new PaletteColor[count];
            for(int index=0;index<count;index++)colors[index]=new(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());
            result.Add(colors);
        }
        return result;
    }

    private static IndexFrame Resolve(IndexFrame[] frames,int index)
    {
        bool[] seen=new bool[frames.Length];
        int at=index;
        while(at>=0&&at<frames.Length&&!seen[at])
        {
            seen[at]=true;
            if(frames[at].Metadata is not null)return frames[at];
            if(frames[at].TargetIndex is not int target)break;
            at=target;
        }
        throw new InvalidDataException("IMG linked frame target is invalid.");
    }

    private static byte[] DecodeFrame(FrameMeta frame,byte[] compressed,PaletteColor[]? palette,Crop? crop)
    {
        bool indexed=frame.PixelFormat==14&&frame.Compression==6&&palette is {Length:>0};
        int bytesPerPixel=frame.PixelFormat switch {14 or 15=>2,16=>4,_=>throw new InvalidDataException("Unsupported IMG pixel format.")};
        int expected=checked(frame.Width*frame.Height*(indexed?1:bytesPerPixel));
        byte[] pixels;
        if(frame.Compression==5)
        {
            if(compressed.Length!=expected)throw new InvalidDataException("Uncompressed IMG frame length is invalid.");
            pixels=compressed;
        }
        else if(frame.Compression==6)
        {
            pixels=new byte[expected];
            using var input=new MemoryStream(compressed,writable:false);
            using var zlib=new ZLibStream(input,CompressionMode.Decompress);
            zlib.ReadExactly(pixels);
        }
        else throw new InvalidDataException("Unsupported IMG compression.");

        int width=crop?.CanvasWidth??Math.Max(frame.CanvasWidth,frame.X+frame.Width);
        int height=crop?.CanvasHeight??Math.Max(frame.CanvasHeight,frame.Y+frame.Height);
        int left=crop is {} c?width/2+c.X+frame.X:frame.X;
        int top=crop is {} c2?height/2+c2.Y+frame.Y:frame.Y;
        if(width<=0||height<=0||width>1024||height>1024)throw new InvalidDataException("IMG canvas dimensions are invalid.");
        byte[] rgba=new byte[checked(width*height*4)];
        for(int y=0;y<frame.Height;y++)
        {
            int targetY=top+y;
            if(targetY<0||targetY>=height)continue;
            for(int x=0;x<frame.Width;x++)
            {
                int targetX=left+x;
                if(targetX<0||targetX>=width)continue;
                int source=y*frame.Width+x;
                byte red,green,blue,alpha;
                if(indexed)
                {
                    var color=palette![pixels[source]%palette.Length];
                    (red,green,blue,alpha)=(color.Red,color.Green,color.Blue,color.Alpha);
                }
                else Unpack(frame.PixelFormat,pixels,source*bytesPerPixel,out red,out green,out blue,out alpha);
                if(crop is {LinearDodge:true})
                {
                    byte maximum=Math.Max(red,Math.Max(green,blue));
                    if(maximum==0||alpha==0)(red,green,blue,alpha)=(0,0,0,0);
                    else
                    {
                        red=(byte)Math.Min(255,red*255/maximum);green=(byte)Math.Min(255,green*255/maximum);
                        blue=(byte)Math.Min(255,blue*255/maximum);alpha=(byte)(alpha*maximum/255);
                    }
                }
                int target=(targetY*width+targetX)*4;
                rgba[target]=red;rgba[target+1]=green;rgba[target+2]=blue;rgba[target+3]=alpha;
            }
        }
        return EncodePng(width,height,rgba);
    }

    private static void Unpack(uint pixelFormat,byte[] pixels,int offset,out byte red,out byte green,out byte blue,out byte alpha)
    {
        if(pixelFormat==16)
        {
            blue=pixels[offset];green=pixels[offset+1];red=pixels[offset+2];alpha=pixels[offset+3];return;
        }
        ushort value=(ushort)(pixels[offset]|(pixels[offset+1]<<8));
        if(pixelFormat==14)
        {
            alpha=(byte)((value&0x8000)!=0?255:0);
            red=Expand5((value>>10)&0x1F);green=Expand5((value>>5)&0x1F);blue=Expand5(value&0x1F);
        }
        else
        {
            alpha=Expand4((value>>12)&0xF);red=Expand4((value>>8)&0xF);green=Expand4((value>>4)&0xF);blue=Expand4(value&0xF);
        }
    }

    private static byte Expand5(int value)=>(byte)((value<<3)|(value>>2));
    private static byte Expand4(int value)=>(byte)((value<<4)|value);

    private static byte[] ReadV5(BinaryReader reader,Stream stream,NpkEntry entry,int frameCount,int frameIndex,Crop? crop)
    {
        int textureCount=reader.ReadInt32();reader.ReadInt32();int paletteCount=reader.ReadInt32();
        if(textureCount is <0 or >10000||paletteCount is <0 or >65536)throw new InvalidDataException("IMG v5 table count is invalid.");
        var palette=new PaletteColor[paletteCount];
        for(int index=0;index<palette.Length;index++)palette[index]=new(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());
        var textures=new Texture[textureCount];
        for(int index=0;index<textures.Length;index++)
        {
            textures[index]=new(reader.ReadInt32(),reader.ReadUInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
            var texture=textures[index];
            if(texture.Length<0||texture.FullLength<0||texture.Width<=0||texture.Height<=0||texture.Width>4096||texture.Height>4096)
                throw new InvalidDataException("IMG v5 texture metadata is invalid.");
        }
        var frames=new V5Frame[frameCount];
        var direct=new List<V5Frame>();
        for(int index=0;index<frames.Length;index++)
        {
            uint pixel=reader.ReadUInt32();
            if(pixel==17)
            {
                frames[index]=new(17,0,0,0,0,0,0,0,0,reader.ReadInt32(),null,0,0,0,0,false);
                continue;
            }
            var frame=new V5Frame(pixel,reader.ReadUInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),
                reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),null,null,0,0,0,0,false);
            if(frame.Width<0||frame.Height<0||frame.CompressedLength<0||frame.Width>4096||frame.Height>4096)
                throw new InvalidDataException("IMG v5 frame metadata is invalid.");
            if(frame.PixelFormat<17&&frame.CompressedLength>0){frames[index]=frame;direct.Add(frame);continue;}
            reader.ReadInt32(); // target index is not needed for icon frames but must be consumed
            frames[index]=frame.WithTarget(reader.ReadInt32()) with
            {
                TextureIndex=reader.ReadInt32(),Left=reader.ReadInt32(),Top=reader.ReadInt32(),Right=reader.ReadInt32(),Bottom=reader.ReadInt32(),
                Rotate=reader.ReadInt32()!=0
            };
        }
        long end=(long)entry.Offset+entry.Length;
        var decodedTextures=new Dictionary<int,V5TextureData>();
        for(int index=0;index<textures.Length;index++)
        {
            var texture=textures[index];Guard(stream,end,texture.Length);
            byte[] raw=reader.ReadBytes(texture.Length);
            decodedTextures[index]=new(texture.Width,texture.Height,DecodePixels(texture.PixelFormat,DecompressIfNeeded(raw,texture.FullLength),texture.Width,texture.Height,palette));
        }
        var decodedDirect=new Dictionary<V5Frame,V5TextureData>();
        foreach(var frame in direct)
        {
            Guard(stream,end,frame.CompressedLength);
            byte[] raw=reader.ReadBytes(frame.CompressedLength);
            byte[] pixels=frame.Compression is 6 or 7?Inflate(raw,0):raw;
            decodedDirect[frame]=new(frame.Width,frame.Height,DecodePixels(frame.PixelFormat,pixels,frame.Width,frame.Height,palette));
        }
        var selected=Resolve(frames,frameIndex);
        V5TextureData data;
        if(selected.PixelFormat<17&&selected.CompressedLength>0)
        {
            if(!decodedDirect.TryGetValue(selected,out data!))throw new InvalidDataException("IMG v5 direct frame data is missing.");
        }
        else
        {
            if(selected.TextureIndex is not int textureIndex||!decodedTextures.TryGetValue(textureIndex,out var atlas))
                throw new InvalidDataException("IMG v5 texture atlas is missing.");
            data=CropAtlas(atlas,selected.Left,selected.Top,selected.Right,selected.Bottom,selected.Rotate);
        }
        var meta=new FrameMeta(selected.PixelFormat,selected.Compression,data.Width,data.Height,0,selected.X,selected.Y,selected.CanvasWidth,selected.CanvasHeight);
        return DecodeRgba(meta,data.Rgba,crop);
    }

    private static void Guard(Stream stream,long end,int length)
    {
        if(length<0||stream.Position<0||stream.Position+length>end)throw new InvalidDataException("IMG v5 data exceeds its NPK entry.");
    }

    private static V5Frame Resolve(V5Frame[] frames,int index)
    {
        bool[] seen=new bool[frames.Length];
        int at=index;
        while(at>=0&&at<frames.Length&&!seen[at])
        {
            seen[at]=true;
            if(frames[at].TargetIndex is not int target)return frames[at];
            at=target;
        }
        throw new InvalidDataException("IMG v5 linked frame target is invalid.");
    }

    private static byte[] DecompressIfNeeded(byte[] raw,int fullLength)
    {
        if(fullLength==0)return raw;
        byte[] result=Inflate(raw,fullLength);
        if(result.Length!=fullLength)throw new InvalidDataException("IMG v5 decompressed length is invalid.");
        return result;
    }

    private static byte[] Inflate(byte[] raw,int expected=0)
    {
        using var input=new MemoryStream(raw,writable:false);
        using var zlib=new ZLibStream(input,CompressionMode.Decompress);
        using var output=expected>0?new MemoryStream(expected):new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] DecodePixels(uint pixelFormat,byte[] pixels,int width,int height,PaletteColor[]? palette=null)
    {
        int count=checked(width*height);
        bool indexed=palette is {Length:>0}&&pixels.Length==count&&pixelFormat-14<=2;
        if(indexed)
        {
            byte[] rgba=new byte[checked(count*4)];
            for(int index=0;index<count;index++)
            {
                if(pixels[index]>=palette!.Length)throw new InvalidDataException("IMG v5 palette index is invalid.");
                var color=palette[pixels[index]];
                rgba[index*4]=color.Red;rgba[index*4+1]=color.Green;rgba[index*4+2]=color.Blue;rgba[index*4+3]=color.Alpha;
            }
            return rgba;
        }
        if(pixelFormat is 14 or 15 or 16)
        {
            int bytes=pixelFormat==16?4:2;
            if(pixels.Length<count*bytes)throw new InvalidDataException("IMG v5 pixel data is truncated.");
            byte[] rgba=new byte[checked(count*4)];
            for(int index=0;index<count;index++)Unpack(pixelFormat,pixels,index*bytes,out rgba[index*4],out rgba[index*4+1],out rgba[index*4+2],out rgba[index*4+3]);
            return rgba;
        }
        if(pixelFormat is 18 or 19 or 20)
        {
            if(pixels.Length<128||pixels[0]!=68||pixels[1]!=68||pixels[2]!=83||pixels[3]!=32)
                throw new InvalidDataException("Unsupported IMG v5 texture format.");
            string expected=pixelFormat switch {18=>"DXT1",19=>"DXT3",_=>"DXT5"};
            if(!Encoding.ASCII.GetString(pixels,84,4).Equals(expected,StringComparison.Ordinal))
                throw new InvalidDataException("IMG v5 DDS compression does not match its pixel format.");
            return DecodeDds(pixels.AsSpan(128),width,height,pixelFormat);
        }
        throw new InvalidDataException("Unsupported IMG v5 texture format.");
    }

    private static byte[] DecodeDds(ReadOnlySpan<byte> data,int width,int height,uint format)
    {
        int blockBytes=format==18?8:16;
        int blocksX=(width+3)/4,blocksY=(height+3)/4;
        if(data.Length<blocksX*blocksY*blockBytes)throw new InvalidDataException("IMG v5 DDS block data is truncated.");
        byte[] rgba=new byte[width*height*4];
        Span<byte> alpha=new byte[8];
        Span<byte> colors=new byte[16];
        int offset=0;
        for(int blockY=0;blockY<blocksY;blockY++)
        for(int blockX=0;blockX<blocksX;blockX++)
        {
            alpha.Clear();colors.Clear();
            int at=offset;
            if(format==19)at+=8;
            else if(format==20){DecodeBc4(data.Slice(offset,8),alpha);at+=8;}
            ushort c0=BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(at,2)),c1=BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(at+2,2));
            Expand565(c0,colors,0);Expand565(c1,colors,4);
            if(format==18&&c0<=c1)
            {
                for(int i=0;i<3;i++)colors[8+i]=(byte)((colors[i]+colors[4+i])/2);
                colors[11]=255;colors[12]=colors[13]=colors[14]=colors[15]=0;
            }
            else
            {
                for(int i=0;i<3;i++)
                {
                    colors[8+i]=(byte)((2*colors[i]+colors[4+i])/3);
                    colors[12+i]=(byte)((colors[i]+2*colors[4+i])/3);
                }
                colors[11]=colors[15]=255;
            }
            uint indices=BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(at+4,4));
            ulong alphaIndices=0;
            if(format==20)for(int i=0;i<6;i++)alphaIndices|=(ulong)data[offset+2+i]<<(i*8);
            for(int pixel=0;pixel<16;pixel++)
            {
                int x=blockX*4+pixel%4,y=blockY*4+pixel/4;
                if(x>=width||y>=height)continue;
                int index=(int)((indices>>(pixel*2))&3);
                int target=(y*width+x)*4;
                data_assign(colors[index*4],colors[index*4+1],colors[index*4+2]);
                rgba[target+3]=format switch
                {
                    19=>(byte)(((BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset,8))>>(pixel*4))&0xF)*17),
                    20=>alpha[(int)((alphaIndices>>(pixel*3))&7)],
                    _=>colors[index*4+3]
                };
                void data_assign(byte r,byte g,byte b){rgba[target]=r;rgba[target+1]=g;rgba[target+2]=b;}
            }
            offset+=blockBytes;
        }
        return rgba;
    }

    private static void DecodeBc4(ReadOnlySpan<byte> block,Span<byte> output)
    {
        output[0]=block[0];output[1]=block[1];
        if(output[0]>output[1])
        {
            for(int i=1;i<=6;i++)output[i+1]=(byte)(((7-i)*output[0]+i*output[1])/7);
            return;
        }
        for(int i=1;i<=4;i++)output[i+1]=(byte)(((5-i)*output[0]+i*output[1])/5);
        output[6]=0;output[7]=255;
    }

    private static void Expand565(ushort value,Span<byte> output,int offset)
    {
        output[offset]=Expand5((value>>11)&0x1F);
        int green=(value>>5)&0x3F;output[offset+1]=(byte)((green<<2)|(green>>4));
        output[offset+2]=Expand5(value&0x1F);output[offset+3]=255;
    }

    private static V5TextureData CropAtlas(V5TextureData source,int left,int top,int right,int bottom,bool rotate)
    {
        if(left<0||top<0||right<=left||bottom<=top||right>source.Width||bottom>source.Height)
            throw new InvalidDataException("IMG v5 atlas crop is invalid.");
        int width=right-left,height=bottom-top,outputWidth=rotate?height:width,outputHeight=rotate?width:height;
        byte[] rgba=new byte[checked(outputWidth*outputHeight*4)];
        for(int y=0;y<height;y++)
        for(int x=0;x<width;x++)
        {
            int sourceOffset=((top+y)*source.Width+left+x)*4;
            int targetX=rotate?y:x,targetY=rotate?x:y;
            Buffer.BlockCopy(source.Rgba,sourceOffset,rgba,(targetY*outputWidth+targetX)*4,4);
        }
        return new(outputWidth,outputHeight,rgba);
    }

    private static byte[] DecodeRgba(FrameMeta frame,byte[] rgba,Crop? crop)
    {
        if(rgba.Length!=checked(frame.Width*frame.Height*4))throw new InvalidDataException("IMG RGBA frame length is invalid.");
        int width=crop?.CanvasWidth??Math.Max(frame.CanvasWidth,frame.X+frame.Width);
        int height=crop?.CanvasHeight??Math.Max(frame.CanvasHeight,frame.Y+frame.Height);
        int left=crop is {} c?width/2+c.X+frame.X:frame.X;
        int top=crop is {} c2?height/2+c2.Y+frame.Y:frame.Y;
        if(width<=0||height<=0||width>1024||height>1024)throw new InvalidDataException("IMG canvas dimensions are invalid.");
        byte[] canvas=new byte[checked(width*height*4)];
        for(int y=0;y<frame.Height;y++)
        {
            int targetY=top+y;if(targetY<0||targetY>=height)continue;
            for(int x=0;x<frame.Width;x++)
            {
                int targetX=left+x;if(targetX<0||targetX>=width)continue;
                int source=(y*frame.Width+x)*4,target=(targetY*width+targetX)*4;
                byte red=rgba[source],green=rgba[source+1],blue=rgba[source+2],alpha=rgba[source+3];
                if(crop is {LinearDodge:true})
                {
                    byte maximum=Math.Max(red,Math.Max(green,blue));
                    if(maximum==0||alpha==0)(red,green,blue,alpha)=(0,0,0,0);
                    else
                    {
                        red=(byte)Math.Min(255,red*255/maximum);green=(byte)Math.Min(255,green*255/maximum);
                        blue=(byte)Math.Min(255,blue*255/maximum);alpha=(byte)(alpha*maximum/255);
                    }
                }
                canvas[target]=red;canvas[target+1]=green;canvas[target+2]=blue;canvas[target+3]=alpha;
            }
        }
        return EncodePng(width,height,canvas);
    }

    private static byte[] EncodePng(int width,int height,byte[] rgba)
    {
        using var output=new MemoryStream();
        output.Write([137,80,78,71,13,10,26,10]);
        byte[] header=new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0,4),(uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4,4),(uint)height);
        header[8]=8;header[9]=6;
        Chunk(output,"IHDR",header);
        using var compressed=new MemoryStream();
        using(var zlib=new ZLibStream(compressed,CompressionLevel.Fastest,leaveOpen:true))
        for(int row=0;row<height;row++)
        {
            zlib.WriteByte(0);zlib.Write(rgba,row*width*4,width*4);
        }
        Chunk(output,"IDAT",compressed.ToArray());
        Chunk(output,"IEND",[]);
        return output.ToArray();
    }

    private static void Chunk(Stream output,string type,byte[] data)
    {
        byte[] name=Encoding.ASCII.GetBytes(type);
        Span<byte> number=stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number,(uint)data.Length);output.Write(number);
        output.Write(name);output.Write(data);
        byte[] crcInput=new byte[name.Length+data.Length];
        Buffer.BlockCopy(name,0,crcInput,0,name.Length);Buffer.BlockCopy(data,0,crcInput,name.Length,data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(number,Crc32(crcInput));output.Write(number);
    }

    private static uint Crc32(byte[] data)
    {
        uint crc=uint.MaxValue;
        foreach(byte value in data)
        {
            crc^=value;
            for(int bit=0;bit<8;bit++)crc=(crc>>1)^(0xEDB88320u&(0-(crc&1)));
        }
        return ~crc;
    }
}
