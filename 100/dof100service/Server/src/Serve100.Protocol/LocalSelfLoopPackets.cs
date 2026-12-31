using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalSelfLoopRequest(Guid Id,uint Offer,uint Version,uint Times);
public readonly record struct LocalSelfLoopPick(uint Key,uint Version,uint Times);
public enum LocalShortcutAction : byte {Pickup=1,Sell=2,Disjoint=3,Left=4,Right=5,Up=6,Down=7}
public readonly record struct LocalShortcutRequest(uint Id,LocalShortcutAction Action,byte Mask,byte PetMask);
/// <summary>原版商店窗口里的一格。Manage 为真时点“购买”是管理操作，不是兑换。Name 为空就用物品自己的名字。</summary>
public sealed record LocalSelfLoopRow(bool Manage,uint Key,uint Version,uint Item,string Name="",uint Gold=0,uint Material=0,uint MaterialCount=0)
{
    /// <summary>第几个标签，从 1 开始；0 只出现在第一页“商店”。</summary>
    public byte Tag {get;init;}
    public ushort Jobs {get;init;}=ushort.MaxValue;
}

/// <summary>内辅“自循环”用的本服扩展包，借客户端原生发包函数发出，不是原版协议。C2S class1/opcode 0x7F44。</summary>
public static class LocalSelfLoopPackets
{
    public const ushort Opcode=0x7F44;
    public const uint PingMagic=0x31504C53; // "SLP1"
    public const int PingLength=8;
    public const uint BindMagic=0x31424C53; // "SLB1"
    public const int BindLength=8;
    public const uint ShortcutMagic=0x31414C53; // "SLA1"
    public const int ShortcutLength=12;
    public const uint WarpMagic=0x31574C53; // "SLW1"
    public const int WarpLength=20;
    public const uint ExchangeMagic=0x31584C53; // "SLX1"
    public const int ExchangeLength=32;
    public const uint OpenMagic=0x314F4C53; // "SLO1"
    public const int OpenLength=8;
    public const uint PickMagic=0x314D4C53; // "SLM1"
    public const int PickLength=16;
    public const uint ShelfMagic=0x31534C53; // "SLS1"
    /// <summary>借 N488 送货架用的私有类型，原版客户端不认识会直接忽略。</summary>
    public const byte ShelfMode=0xE1;
    public const int MaximumRows=400,MaximumName=60,MaximumTitle=7,MaximumLabel=15;
    /// <summary>连接测试：U32 标识、U32 编号。编号由插件自增，只用来对上回话。</summary>
    public static uint ReadPing(ReadOnlySpan<byte> body)
    {
        if(body.Length!=PingLength||BinaryPrimitives.ReadUInt32LittleEndian(body)!=PingMagic)
            throw new ProtocolException("Invalid self-loop ping");
        return BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
    }
    /// <summary>认领：U32 标识、U32 随机编号。插件随后在本机管道里带同一编号，服务端就知道按键来自哪个角色。</summary>
    public static bool IsBind(ReadOnlySpan<byte> body)=>Is(body,BindMagic);
    public static uint ReadBind(ReadOnlySpan<byte> body)
    {
        if(body.Length!=BindLength||!IsBind(body))throw new ProtocolException("Invalid self-loop bind");
        return BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
    }
    /// <summary>连接内递增的请求号、动作、普通装备和宠物装备品质掩码、保留零。身份和目标物品均由服务端决定。</summary>
    public static bool IsShortcut(ReadOnlySpan<byte> body)=>Is(body,ShortcutMagic);
    public static LocalShortcutRequest ReadShortcut(ReadOnlySpan<byte> body)
    {
        if(body.Length!=ShortcutLength||!IsShortcut(body)||body[11]!=0)
            throw new ProtocolException("Invalid shortcut request");
        uint id=BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        var action=(LocalShortcutAction)body[8];
        if(id==0||!Enum.IsDefined(action)
            ||action is not (LocalShortcutAction.Sell or LocalShortcutAction.Disjoint)&&(body[9]!=0||body[10]!=0))
            throw new ProtocolException("Invalid shortcut action or grades");
        return new(id,action,body[9],body[10]);
    }
    /// <summary>地图瞬移：U32 标识、U32 城镇、U32 区域、U32 横坐标、U32 纵坐标，都是客户端世界地图上点选的结果。</summary>
    public static bool IsWarp(ReadOnlySpan<byte> body)=>Is(body,WarpMagic);
    public static LocalTeleportRequest ReadWarp(ReadOnlySpan<byte> body)
    {
        if(body.Length!=WarpLength||!IsWarp(body))throw new ProtocolException("Invalid self-loop warp");
        uint town=BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),area=BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
            x=BinaryPrimitives.ReadUInt32LittleEndian(body[12..]),y=BinaryPrimitives.ReadUInt32LittleEndian(body[16..]);
        if(town>byte.MaxValue||area>byte.MaxValue||x>=0x7FFF||y>=0x7FFF)throw new ProtocolException("Invalid self-loop warp point");
        return new(0,0,0,town,(byte)area,(ushort)x,(ushort)y);
    }
    /// <summary>兑换：U32 标识、U32 商品、U32 货架版本、U32 次数、16 字节唯一编号。不带价格，也不带任何身份。</summary>
    public static LocalSelfLoopRequest ReadExchange(ReadOnlySpan<byte> body)
    {
        if(body.Length!=ExchangeLength||!IsExchange(body))throw new ProtocolException("Invalid self-loop exchange");
        return new(new(body[16..]),BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[12..]));
    }
    public static bool IsExchange(ReadOnlySpan<byte> body)=>Is(body,ExchangeMagic);
    private static bool Is(ReadOnlySpan<byte> body,uint magic)=>body.Length>=4&&BinaryPrimitives.ReadUInt32LittleEndian(body)==magic;
    /// <summary>打开商店：U32 标识、U32 页面（0 商店，1 回收）。</summary>
    public static bool IsOpen(ReadOnlySpan<byte> body)=>Is(body,OpenMagic);
    public static bool IsRecycle(ReadOnlySpan<byte> body)=>IsOpen(body)&&BinaryPrimitives.ReadUInt32LittleEndian(body[4..])==1;
    /// <summary>管理操作：U32 标识、U32 行号、U32 页面编号、U32 数量。</summary>
    public static bool IsPick(ReadOnlySpan<byte> body)=>Is(body,PickMagic);
    public static LocalSelfLoopPick ReadPick(ReadOnlySpan<byte> body)
    {
        if(body.Length!=PickLength||!IsPick(body))throw new ProtocolException("Invalid self-loop pick");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),BinaryPrimitives.ReadUInt32LittleEndian(body[12..]));
    }
    public static void Validate(ReadOnlySpan<byte> body)
    {
        if(IsExchange(body))ReadExchange(body);
        else if(IsPick(body))ReadPick(body);
        else if(IsBind(body))ReadBind(body);
        else if(IsShortcut(body))ReadShortcut(body);
        else if(IsWarp(body))ReadWarp(body);
        else if(!IsOpen(body))ReadPing(body);
        else if(body.Length!=OpenLength)throw new ProtocolException("Invalid self-loop open");
    }
    /// <summary>货架：U8 类型、U32 标识、U32 后面的字节数、标题、U16 行数，每行 U8 管理、6 个 U32、名字。
    /// 后面是标签：U8 个数和名字；职业下拉：U8 个数和名字，按职业编号排；最后每行 U8 标签、U16 职业。文字是 U8 字数加 UTF-16。</summary>
    public static byte[] Shelf(string title,IReadOnlyCollection<LocalSelfLoopRow> rows,IReadOnlyCollection<string>? tags=null,IReadOnlyCollection<string>? jobs=null)
    {
        static void Text(PacketWriter to,string text,int maximum)
        {
            if(text.Length>maximum)text=text[..maximum];
            to.U8((byte)text.Length);foreach(char c in text)to.U16(c);
        }
        var body=new PacketWriter();Text(body,title,MaximumTitle);
        body.U16((ushort)Math.Min(rows.Count,MaximumRows));
        foreach(var row in rows.Take(MaximumRows))
        {
            body.U8(row.Manage?(byte)1:(byte)0).U32(row.Key).U32(row.Version).U32(row.Item).U32(row.Gold).U32(row.Material).U32(row.MaterialCount);
            Text(body,row.Name,MaximumName);
        }
        foreach(var names in new[]{tags??[],jobs??[]})
        {
            body.U8((byte)names.Count);foreach(string name in names)Text(body,name,MaximumLabel);
        }
        foreach(var row in rows.Take(MaximumRows))body.U8(row.Tag).U16(row.Jobs);
        return new PacketWriter().U8(ShelfMode).U32(ShelfMagic).Block(body.Bytes()).Bytes();
    }
}
