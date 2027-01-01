using System.Text;

namespace Serve100.Protocol;

public sealed record LocalCreateCharacterRequest(byte Job, string Name, byte[] Options);
public sealed record LocalSelectCharacterRequest(ushort Index);
public sealed record LocalBootstrapRequest(byte[] Opaque)
{
    // Native tutorial sender: U8(0), U32(stage), U8(1). Other guide stages
    // remain opaque and must not complete a pending opening.
    public bool CompletesOpening=>Opaque is [0,31,0,0,0,1];
}
public sealed record LocalExitRequest(byte Reason);
public sealed record LocalPingRequest(byte[] Opaque, uint Tick);
public sealed record LocalQuestAcceptRequest(ushort QuestId);
public sealed record LocalTownChangeRequest(uint Town, byte Area, ushort X, ushort Y, byte Direction,
    uint PreviousTown, byte PreviousArea, byte[] OpaqueTail)
{
    // The matched WarpGate producer writes previousArea U16, an opaque U32=0
    // and kind5/6. Retain the historical DTO and unrelated six-byte tails.
    public byte CanonicalSeriaWarpKind => OpaqueTail.Length==6 && OpaqueTail.AsSpan(0,5).IndexOfAnyExcept((byte)0)<0
        && OpaqueTail[5] is 5 or 6 ? OpaqueTail[5] : (byte)0;
    // NPC confirmation window 0x543 writes target NPC U32 at body16;
    // previousArea's high byte and transfer kind remain zero.
    public uint CanonicalTargetNpcId => OpaqueTail.Length==6 && OpaqueTail[0]==0 && OpaqueTail[5]==0
        ?System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(OpaqueTail.AsSpan(1,4)):0;
}
public sealed record LocalPositionRequest(ushort X, ushort Y, byte GridDirection, ushort Speed);
public sealed record LocalMotionRequest(ushort X, ushort Y, byte GridDirection, ushort Speed,
    byte VisualState, ushort StateParameter);

/// <summary>Native stat fields used by the current local actor projection.</summary>
public sealed record LocalStatsView(uint HpMax, uint MpMax, ushort Strength, ushort Vitality,
    ushort Intelligence, ushort Spirit, short FireResistance, short WaterResistance,
    short DarkResistance, short LightResistance, uint InventoryLimit, ushort HpRegenSpeed,
    ushort MpRegenSpeed, uint MoveSpeed, ushort AttackSpeed, ushort CastSpeed,
    ushort HitRecovery, ushort JumpPower, uint Weight);

/// <summary>
/// Wire projection of a local character with an optional plain weapon, no learned skills or pet.
/// Stats is the independently validated native 92-byte stat block. This DTO owns
/// no gameplay state and does not reference the Game project.
/// </summary>
public sealed record LocalCharacterView(ushort Id, string Name, byte Job, byte Level, byte GrowType,
    uint Created, byte[] Stats, bool TutorialDone, byte Town=38, byte Area=1, ushort X=450,
    ushort Y=234, byte Direction=5, byte AreaState=3, ulong Experience=0,
    ushort FatigueUsed=0, ushort FatigueLimit=156, LocalWeaponView? Weapon=null)
{
    public IReadOnlyList<LocalEquipmentView> Worn { get; init; } = [];
    public uint WeaponSkin {get;init;}
    /// <summary>黑色大地纹样「毁灭、绝望、恐怖」的刻印阶段。</summary>
    public IReadOnlyList<byte> OzmaPatterns {get;init;}=[0,0,0];
    public uint GuildId {get;init;}
    public uint SmallGroupId {get;init;}
    public LocalCreatureView? Pet { get; init; }
    public LocalCreatureView? PetSkin { get; init; }
    public LocalNameTagView? NameTag { get; init; }
    public IReadOnlyList<LocalActorSkillView> Skills { get; init; } = [];
    public IReadOnlyList<LocalActorSkillView>? SecondSkills {get;init;}
    public byte SkillStyle {get;init;}=255;
    // 优享礼遇个人标志：N2 Mode0 资料 +0x62。
    public bool Privilege {get;init;}
    public bool BlackDiamond {get;init;}
    public byte FavoriteSlot {get;init;}
    public byte DisplayFlags {get;init;}=LocalGameOptionPackets.DefaultDisplayFlags;
    public ushort Mood {get;init;}
    public bool AuraVisible {get;init;}=true;
    public ushort BuffSkill {get;init;}
    public byte EquipmentSlotMask { get; init; }
    public bool RenamePending {get;init;}
    public bool PurchasedRename {get;init;}
    public bool FiendwarEntry {get;init;}
    public bool PreyEntry {get;init;}
    public bool SirocoEntry {get;init;}
    public bool OzmaEntry {get;init;}
    public byte ServerGroup { get; init; }
    public byte Channel { get; init; }
    public LocalDisguiseView? Disguise { get; init; }
    public byte ExpertJob {get;init;}
    public uint ExpertJobExperience {get;init;}
    public LocalUniqueAvatarActionView? UniqueAvatarAction {get;init;}
    public LocalProficiencyView Proficiency {get;init;}
    public uint AdventureLevel {get;init;}
    public string AdventureName {get;init;}="";
    public IReadOnlyList<LocalTalismanView> Talismans {get;init;}=[];
    public uint CloneTitle {get;init;}
    // 九个符文孔依次对应护石槽 34..36，每枚护石三个；0 表示空孔。
    public IReadOnlyList<uint> SocketedRunes {get;init;}=[];
    // 佩戴中的未央玉石，槽位 200..208。
    public IReadOnlyList<LocalWornJadeView> Jades {get;init;}=[];
    // 100CN 20261218-022507 / conn9 N2 247,727 and N37 277..405.
    // Account EXP and the growth capsule continue accruing beyond level 100.
    internal static ulong VisibleExperience(byte level,ulong accumulated)=>
        level==100?Math.Min(accumulated,5_317_313_722UL):accumulated;
    internal ulong ActorExperience=>VisibleExperience(Level,Experience);
}
public readonly record struct LocalProficiencyView(uint Level,ulong Experience);
public sealed record LocalUniqueAvatarActionView(byte Action,byte Kind);
public sealed record LocalDisguiseView(byte Kind,uint TemplateId);
public sealed record LocalActorSkillView(ushort Slot,ushort Id,byte Level);
/// <summary>Options 是实例 +128 起的 16 字节：四个词条编号、四个数值和填充。</summary>
public sealed record LocalWornJadeView(byte Slot,uint TemplateId,byte[] Options);
public sealed record LocalNameTagView(uint TemplateId,uint ExpiresAt);

public sealed record LocalWeaponView(uint TemplateId,uint QualitySeed,ushort Durability);

/// <summary>
/// Local account/character/town bytes from fixed fae508c character and scene
/// builders. These methods return bodies; PacketCodec owns headers and CRC.
/// Unimplemented inventory/quest/skill notices are not fabricated here.
/// </summary>
public static partial class LocalEntryPackets
{
    public const byte RequestClass=1, NotificationClass=0;
    public const int StatsBytes=92, MaximumCharacters=100;
    public const ushort LoginOpcode=1, RosterOpcode=2, ExitOpcode=3, SelectOpcode=4,
        CreateOpcode=5, ReturnOpcode=7, ListOpcode=8, PositionOpcode=22, AreaOpcode=23,
        TownOpcode=24, FatigueOpcode=36, TownChangeOpcode=36, MotionOpcode=623,
        RoomReturnOpcode=1418, SeriaSignOpcode=1367, SyncOpcode=120, BootstrapOpcode=143,
        SceneIndexInitializeOpcode=376, SceneCompleteOpcode=124, ActorDisplayOpcode=9, QuestAcceptOpcode=31,
        EmptyRosterProbeOpcode=679, NameOpcode=692, LevelOpcode=1378, PingOpcode=1715;
    public const byte NameUnavailable=20, CreateNameUnavailable=18, SlotsFull=4;
    private static readonly Encoding CharacterEncoding=CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static void ReadListRequest(ReadOnlySpan<byte> body)
    {
        if(!body.SequenceEqual(new byte[]{255,255,2}))
            throw new ProtocolException("Local roster request must be FF FF 02");
    }
    /// <summary>进城后的 C8：U16 目标角色编号、U8 模式（3 为右键“查看信息”），部分模式再带一个 U32。</summary>
    public static (ushort Actor,byte Mode) ReadUserInfoRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (3 or 7)||body[2]==2)throw new ProtocolException("Character information request differs from the native query");
        return (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body),body[2]);
    }
    public static bool IsListRequest(ReadOnlySpan<byte> body)=>body.SequenceEqual(new byte[]{255,255,2});
    public static void ReadEmptyRosterProbeRequest(ReadOnlySpan<byte> body)
    {
        // Fixed fae source gates this one-time probe after a truly empty
        // roster. No independent captured request has been found; the owner
        // supplies the phase/empty-roster condition and returns failure 00 00.
        if(!body.SequenceEqual(new byte[]{32,0}))
            throw new ProtocolException("Empty roster probe must be 20 00");
    }
    public static void ReadEmptyRequest(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty)throw new ProtocolException("Local request must have an empty body");
    }
    public static LocalTownChangeRequest ReadTownChangeRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length!=21)throw new ProtocolException("Town change request must contain 21 bytes");
        var reader=new PacketReader(body);uint town=reader.U32();byte area=reader.U8();
        ushort x=reader.U16(),y=reader.U16();byte direction=reader.U8();
        uint previousTown=reader.U32();byte previousArea=reader.U8();
        // Fixed fae ClientRequests.NonnegativeInt32 rejects the upper signed
        // range. Town/coordinate/phase/door rules belong to the Game owner.
        // 比拉谢尔号码头出口在 PVF 里写的是 -2/-2：目的地由玩家在码头窗口里选，走进出口时客户端先发
        // 这条 -2/-2、坐标 0/0 的请求。它不是真实城镇，由 Game 按无此路线回绝，不能当成坏包断线。
        bool dockExit=town==uint.MaxValue-1&&area==254&&x==0&&y==0;
        if(town>int.MaxValue&&!dockExit || previousTown>int.MaxValue)
            throw new ProtocolException("Town request exceeds the fixed fae signed identifier boundary");
        // Retain the six bytes for ordinary sources. CanonicalSeriaWarpKind
        // separately recognizes the matched WarpGate producer's zero prefix.
        byte[] opaque=reader.Raw(6).ToArray();reader.End();
        return new(town,area,x,y,direction,previousTown,previousArea,opaque);
    }
    public static void ReadRoomReturnRequest(ReadOnlySpan<byte> body)=>ReadEmptyRequest(body);
    public static LocalPositionRequest ReadPositionRequest(ReadOnlySpan<byte> body)
    {
        // Native35 producer03C3FE20 uses the same actor+DC8/+DC4 grid
        // calculation as623:1..9. This byte is not the actor's stored facing.
        if(body.Length!=7)throw new ProtocolException("Native town position request must contain 7 bytes");
        var reader=new PacketReader(body);ushort x=reader.U16(),y=reader.U16();byte grid=reader.U8();
        ushort speed=reader.U16();reader.End();
        if(grid is <1 or >9)throw new ProtocolException("Native position axis code must be 1 to 9");
        return new(x,y,grid,speed);
    }
    public static LocalMotionRequest ReadMotionRequest(ReadOnlySpan<byte> body)
    {
        // Native producer03C3FC00..03C3FE13 writes this complete 13-byte body.
        // Its grid code is1..9, also written by the seven-byte C2S35 producer.
        if(body.Length!=13)throw new ProtocolException("Native town motion request must contain 13 bytes");
        var reader=new PacketReader(body);ushort x=reader.U16(),y=reader.U16();byte grid=reader.U8();
        ushort speed=reader.U16();byte state=reader.U8();ushort parameter=reader.U16();
        byte reservedByte=reader.U8();ushort reservedWord=reader.U16();reader.End();
        if(grid is <1 or >9)throw new ProtocolException("Native motion axis code must be 1 to 9");
        if(reservedByte!=0 || reservedWord!=0)throw new ProtocolException("Native motion reserved tail must be zero");
        // The owner decides which state/parameter forms it implements. These
        // are not silently truncated into the seven-byte legacy35 request.
        return new(x,y,grid,speed,state,parameter);
    }
    public static LocalQuestAcceptRequest ReadQuestAcceptRequest(ReadOnlySpan<byte> body)
    {
        // Fixed fae ClientRequests.Quest accepts a U16 ID, optionally
        // preceded by U16 opcode echo. The matched live client uses four bytes.
        if(body.Length is not (2 or 4))throw new ProtocolException("Quest accept request must be two or four bytes");
        var reader=new PacketReader(body);
        if(body.Length==4 && reader.U16()!=QuestAcceptOpcode)throw new ProtocolException("Quest accept opcode echo mismatch");
        ushort id=reader.U16();reader.End();
        if(id is 0 or >=30000)throw new ProtocolException("Quest accept ID outside fixed fae boundary");
        return new(id);
    }
    public static string ReadNameRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);string name=ReadName(ref reader);reader.End();return name;
    }
    // C1/6：列表序号 U16 + 名字（U32 长度 + GBK）。2026-12-23 实测 05 00 | 06 00 00 00 | "123123"。
    public static (ushort Index,string Name) ReadDeleteRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);ushort index=reader.U16();string name=ReadName(ref reader);reader.End();return (index,name);
    }
    public static byte[] DeleteAccepted(ushort character)=>new PacketWriter(3).U8(1).U16(character).Bytes();
    public static LocalCreateCharacterRequest ReadCreateRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte job=reader.U8();
        if(job>15)throw new ProtocolException("Character creation job exceeds the native field range");
        string name=ReadName(ref reader);
        if(reader.Remaining>64)throw new ProtocolException("Character creation options exceed the fae opaque boundary");
        // The supported native twelve-byte tail is validated separately, before
        // converting its selected branch into a Game command.
        return new(job,name,reader.Raw(reader.Remaining).ToArray());
    }
    public static bool IsSupportedCreateOptions(byte job,ReadOnlySpan<byte> options)
    {
        // Native 007E53CE..007E54CE writes twelve U8 fields after the name;
        // offset8 comes from the selected branch, followed by three zero bytes.
        // Keep the remaining flags constrained to the observed ordinary shape.
        return job<=15 && (options.IsEmpty
            || options.Length==12 && options[..8].SequenceEqual(new byte[]{0,0,0,0,0,0,255,0})
                && options[8]<=5 && options[9..].IndexOfAnyExcept((byte)0)<0
            || NativeGrowOffset(options)>=0);
    }
    // 未打补丁的 37.9.13 客户端：名字后是 00 00 00 FF 00 <grow> 再补零，比 S9A1 补丁版少 3 个前导零。
    // 成品登录器拉起的客户端在 FF 前写 6 个零，形状相同，只是前导零更多。
    private static int NativeGrowOffset(ReadOnlySpan<byte> options)
    {
        for(int zeros=3;zeros<=6;zeros++)
        {
            int grow=zeros+2;
            if(options.Length>=grow+1 && options.Length<=19 && options[..zeros].IndexOfAnyExcept((byte)0)<0
                && options[zeros]==255 && options[zeros+1]==0 && options[grow]<=5 && options[(grow+1)..].IndexOfAnyExcept((byte)0)<0)
                return grow;
        }
        return -1;
    }
    public static byte ReadCreateGrowType(byte job,ReadOnlySpan<byte> options)
    {
        if(!IsSupportedCreateOptions(job,options))throw new ProtocolException("Unsupported character creation options");
        return options.IsEmpty?(byte)0:NativeGrowOffset(options) is >=0 and var native?options[native]:options[8];
    }
    public static LocalSelectCharacterRequest ReadSelectRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var result=new LocalSelectCharacterRequest(reader.U16());reader.End();return result;
    }
    public static LocalBootstrapRequest ReadBootstrapRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length!=6)throw new ProtocolException("Local bootstrap request must have six opaque bytes");
        return new(body.ToArray());
    }
    public static LocalExitRequest ReadExitRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var result=new LocalExitRequest(reader.U8());reader.End();return result;
    }
    public static LocalPingRequest ReadPingRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte[] opaque=reader.Raw(13).ToArray();
        var result=new LocalPingRequest(opaque,reader.U32());reader.End();return result;
    }
    private static string ReadName(ref PacketReader reader)
    {
        ReadOnlySpan<byte> raw=reader.Block(30);
        if(raw.Length<2)throw new ProtocolException("Character name must contain 2 to 30 encoded bytes");
        string name;
        try{name=CharacterEncoding.GetString(raw).TrimEnd('\0');}
        catch(DecoderFallbackException){throw new ProtocolException("Character name is invalid GB18030");}
        // Semantic name rules belong to the business owner so a known name/
        // create rejection can use its verified failure envelope. The parser
        // owns strict decoding and the encoded block boundary only.
        return name;
    }
    internal static byte[] NameBytes(string name)
    {
        ValidateName(name);byte[] bytes;
        try{bytes=CharacterEncoding.GetBytes(name);}
        catch(EncoderFallbackException){throw new ProtocolException("Character name cannot be encoded as GB18030");}
        if(bytes.Length is <2 or >30)throw new ProtocolException("Character name must contain 2 to 30 encoded bytes");
        return bytes;
    }
    private static void ValidateName(string name)
    {
        if(name is null || name.Length<2 || name.Any(c=>char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new ProtocolException("Invalid character name");
    }
    private static PacketWriter String(PacketWriter writer,string name)=>writer.Block(NameBytes(name));
    // N86/6、20 仅携带角色名。100 级和二觉文案由客户端模板 0x10DD0、0x11728 提供。
    public static byte[] MaxLevelNotice(string name)=>String(new PacketWriter().U8(6),name).Bytes();
    public static byte[] SecondAwakeningNotice(string name)=>String(new PacketWriter().U8(20),name).Bytes();
    private static void Validate(LocalCharacterView character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if(character.Id==0 || character.Job>15 || character.Level==0 || character.Stats is null
            || character.Stats.Length!=StatsBytes || character.Stats[84]>100 || character.FatigueUsed>character.FatigueLimit)
            throw new ProtocolException("Invalid local character wire projection");
        _=NameBytes(character.Name);
        if(character.Disguise is {} disguise&&(disguise.Kind is <1 or >3||disguise.TemplateId is 0 or >int.MaxValue))
            throw new ProtocolException("Disguise projection requires a verified native kind and template");
        if(character.NameTag is {} nameTag && (nameTag.TemplateId is 0 or uint.MaxValue || nameTag.ExpiresAt is 0 or >int.MaxValue))
            throw new ProtocolException("Name tag requires its native template and absolute deadline");
        if(character.Weapon is {} weapon && (weapon.TemplateId is 0 or uint.MaxValue
            || weapon.QualitySeed is 0 or >=999_999_999))throw new ProtocolException("Invalid plain weapon projection");
        if(character.Worn is null || character.Worn.Count>32 || character.Worn.Select(row=>row.Slot).Distinct().Count()!=character.Worn.Count)
            throw new ProtocolException("Invalid complete worn projection");
        foreach(var row in character.Worn)LocalEquipmentPackets.Validate(row);
        if(character.Pet is {} pet)_=LocalSpecialAssetsPackets.Creatures([pet]);
        if(character.PetSkin is {} skin)_=LocalSpecialAssetsPackets.Creatures(character.Pet is {} equipped?[equipped,skin]:[skin]);
        if(character.Skills is null || character.Skills.Count>255 || character.Skills.Any(s=>s.Id==0 || s.Level==0)
            || character.Skills.Select(s=>s.Id).Distinct().Count()!=character.Skills.Count || character.Skills.Select(s=>s.Slot).Distinct().Count()!=character.Skills.Count)
            throw new ProtocolException("Invalid actual learned actor skill set");
        if(character.SkillStyle is not (0 or 1 or 255)||character.SkillStyle!=255&&character.SecondSkills is null
            ||character.SecondSkills is {} other&&(other.Count>255||other.Any(s=>s.Id==0||s.Level==0)
                ||other.Select(s=>s.Id).Distinct().Count()!=other.Count||other.Select(s=>s.Slot).Distinct().Count()!=other.Count))
            throw new ProtocolException("Invalid ordinary actor skill styles");
    }

    public static byte[] Ack()=>[1];
    // Native class1 dispatch consumes resultU8/errorU16; op36 then consumes
    // targetTownU32/targetAreaU8. Error0 takes the native transition cleanup
    // path without selecting an unconfirmed localized failure reason.
    public static byte[] TownChangeRejected(uint town,byte area)=>new PacketWriter(8).U8(0).U16(0).U32(town).U8(area).Bytes();
    // Fixed fae case1418 and independent retry packets726/728. FFFFFFFF
    // preserves the native no-match return selector, followed by actual23/24.
    public static byte[] RoomReturnAccepted()=>[1,255,255,255,255];
    // N1367 is a sign, not a teleport. The client skips the room's own town
    // (38), so its same-name sign uses 153 without changing the real exit.
    public static byte[] SeriaSign(ushort returnTown)=>new PacketWriter(4).U32(returnTown==38?153U:returnTown).Bytes();
    // Verified legacy U8 failure grammar: use only routes with known native
    // failure envelopes. Sync120 and Bootstrap143 have no proven failure form.
    public static byte[] Failure(byte code)=>[0,code];
    public static byte[] BootstrapAccepted()=>[1,0];
    // 3060 fin-create #722. The native C42 success body spans two 8-byte blocks.
    public static byte[] TutorialReturnAccepted()=>[1,..new byte[15]];
    public static byte[] SyncAccepted()=>[0,0];
    // Distinct class0 notification, not the class1 synchronization reply.
    // Fixed fae InitialTown and independent pcap packets234/452 have this
    // body; native033DE190 reads two U8 fields. Their precise semantics and
    // any visual loading-barrier implication remain PENDING.
    public static byte[] TownScene()=>[0,0];
    // Fixed fae InitialTown sends this before actor Mode0. The matching
    // launcher remaps 376 to native 362, whose three-U8 reader initializes
    // the scene container index subsequently read by the Mode0 consumer.
    public static byte[] SceneIndexInitialize()=>[0,0,0];
    // 原生客户端没有启动器的 376→362 映射：进城直接发 0/362（16 字节全 0）。
    public static ushort SceneIndexInitializeOp=>Native.NativeGameCodec.Enabled?(ushort)362:SceneIndexInitializeOpcode;
    // Fixed fae and three independent captured town sequences use an empty
    // notice. The matched launcher synthesizes the native state U32 at its
    // read call without consuming wire bytes. Preserve the empty wire body.
    // 原生客户端没有这个合成桩，要从包体读 U32，发 16 字节全 0。
    public static byte[] SceneComplete()=>Native.NativeGameCodec.Enabled?new byte[16]:[];
    public static byte[] ActorDisplayRemove(LocalCharacterView character,bool nativePartyNotices=false)
    {
        Validate(character);
        if(nativePartyNotices)return LocalPartyPackets.Remove(character.Id,character.ServerGroup,character.Channel);
        // Fixed CharacterPackets.Display(c,true), action3. The fixed9999
        // field is preserved without assigning an unconfirmed gameplay name.
        return new PacketWriter(10).U16(1).U16(9999).U16(character.Id).U8(character.ServerGroup).U8(character.Channel).U8(0).U8(3).Bytes();
    }
    public static byte[] ActorDisplayAdd(LocalCharacterView character,bool nativePartyNotices=false)
    {
        Validate(character);
        if(nativePartyNotices)return LocalPartyPackets.Self(character.Id,character.ServerGroup,character.Channel);
        var writer=new PacketWriter(128).U16(1).U16(9999).U16(character.Id).U8(character.ServerGroup).U8(character.Channel).U8(0).U8(0).Raw(new byte[2]);
        return String(writer,character.Name).U8(character.Job).U8(character.Level).U32(0).U8(character.GrowType)
            .U16(0).Raw(new byte[2]).U16(0).Raw(new byte[5]).Bytes();
    }
    // Native reader03423D60 consumes status plus three I32 balances: the account
    // cera, an unidentified balance kept at zero, and the event tokens (欢乐代币).
    public static byte[] AccountWallet(long cera,long eventCera)=>new PacketWriter(13).U8(1)
        .I32((int)Math.Clamp(cera,0,int.MaxValue)).I32(0)
        .I32((int)Math.Clamp(eventCera,0,int.MaxValue)).Bytes();
    public static byte[] Stats(LocalStatsView stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        return new PacketWriter(StatsBytes).U32(stats.HpMax).U32(stats.MpMax)
            .U16(stats.Strength).U16(stats.Vitality).U16(stats.Intelligence).U16(stats.Spirit)
            .U16(unchecked((ushort)stats.FireResistance)).U16(unchecked((ushort)stats.WaterResistance))
            .U16(unchecked((ushort)stats.DarkResistance)).U16(unchecked((ushort)stats.LightResistance))
            .Raw(new byte[36]).U32(stats.InventoryLimit).U16(stats.HpRegenSpeed).U16(stats.MpRegenSpeed)
            .U32(stats.MoveSpeed).U16(stats.AttackSpeed).U16(stats.CastSpeed).U16(stats.HitRecovery)
            .U16(stats.JumpPower).U32(stats.Weight).U8(100).Raw(new byte[7]).Bytes();
    }
    public static byte[] PingAccepted(uint tick)=>new PacketWriter(5).U8(1).U32(tick).Bytes();
    public const uint DefaultRoutingKey=0xDE509F65;
    // Native ACK1: offset 5 is the client's NoPack routing key. The legacy
    // local profile used the fixed token; the multi-player town connection
    // assigns a per-connection unique nonzero key so 0/11 peer rows do not
    // alias each other.
    public static byte[] Login(uint gamePort,byte channelType=1,uint routingKey=DefaultRoutingKey,bool roadChannel=false)
    {
        if(gamePort is 0 or >ushort.MaxValue)throw new ProtocolException("Invalid local game port");
        if(routingKey==0)throw new ProtocolException("Native login routing key must be nonzero");
        // fae ScenePackets.Login: native local login state and loopback endpoint;
        // no user-supplied account/password request exists in this profile.
        // CH71 流放者山脉、CH72 启示之夜、CH73 黑鸦之境的类型依次为 72、74、73。
        if(roadChannel?channelType is not (55 or 77):channelType is not (1 or 8 or 13 or 22 or 39 or 45 or 50 or 51 or 54 or 56 or 63 or 67 or 68 or 69 or 71 or 72 or 73 or 74 or 75 or 76 or 78))throw new ProtocolException("Unsupported local channel type");
        // Native ACK1 third payload byte after result is game+1148's channel type.
        return new PacketWriter(64).Raw([1,1,1,channelType,1]).U32(routingKey)
            .Block(Encoding.ASCII.GetBytes(ChannelDirectoryPackets.AdvertisedAddress)).U32(gamePort).U32(0).Raw(new byte[2]).Raw([1,1]).Raw(new byte[20]).Bytes();
    }
    // Native ACK3 reads an I32 after success even for channel-change reason1.
    // Zero skips the optional post-exit action before closing the old connection.
    public static byte[] ExitAccepted()=>[1,0,0,0,0];
    public static byte[] CreateAccepted(LocalCharacterView character)
    {
        Validate(character);return String(new PacketWriter(37).U8(1).U16(character.Id),character.Name).Bytes();
    }
    public static byte[] Roster(IReadOnlyList<LocalCharacterView> characters,byte capacity=32,byte channel=0)
    {
        ArgumentNullException.ThrowIfNull(characters);
        if(capacity is <32 or >MaximumCharacters||characters.Count>capacity)throw new ProtocolException("Roster exceeds the purchased native character capacity");
        // 原生每角色最多 112 字节基础字段、13 行外观、12 个染色块内容和一个额外光环块。
        // 100CN Mode2 和 Mode0 一样要匹配 CHANNELINFO，区别是 Mode2 没有前置 U16。
        // 区服或频道不符时客户端仍画武器，但跳过每个角色的装扮显示位。
        var writer=new PacketWriter(65536).U8(2);
        if(Native.NativeGameCodec.Enabled)writer.U8(LocalChannelInformationPackets.ServerGroup).U8(channel);
        else writer.U8((byte)characters.Count).U8(5);
        writer
            .U16(capacity).U16(capacity).U16((ushort)characters.Count).U32(0).U16((ushort)characters.Count);
        var ids=new HashSet<ushort>();
        for(int index=0;index<characters.Count;index++)
        {
            var character=characters[index];Validate(character);
            if(!ids.Add(character.Id))throw new ProtocolException("Roster contains a duplicate character identity");
            if(character.PurchasedRename&&!character.RenamePending)throw new ProtocolException("Purchased rename projection requires pending entitlement");
            String(writer.U16((ushort)index),character.Name).U8(character.RenamePending?(byte)1:(byte)0)
                .U8(character.PurchasedRename?(byte)1:(byte)0).U8(character.Job)
                .U8(character.GrowType).U8(character.Level).Raw(new byte[2]);
            if(Native.NativeGameCodec.Enabled)
            {
                NativeAppearance(writer,character);
            }
            else
            {
                var worn=Equipment(character);writer.U8(checked((byte)worn.Count));
                foreach(var row in worn)writer.Raw(LocalEquipmentPackets.Summary(row));
            }
            // Native100 row tail is 68 bytes; offset65 is the favorite slot 1..5, 0 = ordinary list (client sub_1433699E0/sub_140BD0F00).
            var tail=new byte[68];
            if(Native.NativeGameCodec.Enabled)
            {
                // Mode2 尾部 +36 是选角显示标志，+63 是光环开关 U16，+65 才是收藏槽。
                tail[36]=(byte)(4|character.DisplayFlags);
                tail[63]=character.AuraVisible?(byte)1:(byte)0;
                // The selector reads this before C4, long before the N342 quest list.
                // 100CN roster flags start at +49. Project each prerequisite separately.
                tail[49+2]=character.FiendwarEntry?(byte)1:(byte)0;
                tail[49+3]=character.PreyEntry?(byte)1:(byte)0;
                tail[49+6]=character.SirocoEntry?(byte)1:(byte)0;
                tail[49+9]=character.OzmaEntry?(byte)1:(byte)0;
                tail[65]=character.FavoriteSlot;
            }
            writer.Raw(tail);
        }
        return writer.U8(1).U8(0).U32(0).U32(0).Bytes();
    }
    // 与 Host 的 NativeFinishedModule.FirstLoginMode 同一开关（默认首登）。
    private static bool NativeFirstLoginLayout=>Native.NativeGameCodec.Enabled
        &&Environment.GetEnvironmentVariable("SERVE100_NATIVE_FIRST_LOGIN_MODE")!="0";
    public static byte[] Select(LocalCharacterView character,uint initialTown=0,ulong conquerorRemaining=0,ulong skillMasterRemaining=0,ulong crystalRemaining=0,bool nativeOpening=false,
        IReadOnlyList<(ushort Id,uint Value)>? activeQuests=null,bool wulingChannel=false,ulong blackDiamondRemaining=0,ulong growthRemaining=0)
    {
        Validate(character);
        var premiums=new List<(byte Type,ulong Remaining)>(5);
        if(conquerorRemaining!=0)premiums.Add((22,conquerorRemaining));
        if(skillMasterRemaining!=0)premiums.Add((27,skillMasterRemaining));
        if(blackDiamondRemaining!=0)premiums.Add((56,blackDiamondRemaining));
        if(growthRemaining!=0)premiums.Add((84,growthRemaining));
        if(crystalRemaining!=0)premiums.Add((97,crystalRemaining));
        var writer=new PacketWriter(240+premiums.Count*9).U8(1).U32(0).U32(character.Created).U16(character.Id)
            .U16(character.FatigueUsed).U16(character.FatigueLimit)
            // 原生 1/4 的 offset15 是疲劳上限（9C 00），不是 0。
            .U16(Native.NativeGameCodec.Enabled?character.FatigueLimit:(ushort)0);
        // AF044 0338C490: count at offset17, followed by type U8 / seconds U64.
        if(premiums.Count==0)writer.U8(0);else writer.Raw(LocalPremiumPackets.Active(premiums));
        writer.U32(0);
        // 原生 1/4 offset22 起是 30 个任务槽 U16 id + U32 值，空槽 FFFF+0，新角色全空。
        // 已接主线任务必须写进槽里，否则客户端不知道主线任务，出不了赛利亚房间。
        var questSlots=Native.NativeGameCodec.Enabled&&activeQuests is not null?activeQuests.Take(30).ToArray():[];
        for(int index=0;index<30;index++)
            if(index<questSlots.Length)writer.U16(questSlots[index].Id).U32(questSlots[index].Value);
            else writer.U16(ushort.MaxValue).U32(0);
        // CH55 conn143 S1/4 carries 117 in the town byte, not in initialTown.
        byte town=wulingChannel&&character is {Town:117,Area:0}?(byte)117:(byte)38;
        if(nativeOpening)
        {
            // 0338CAED's installed TownByte reader consumes one byte. The next
            // reader 04F19250 consumes flag/count followed by completed U8 keys.
            writer.U32(0).U8(checked((byte)initialTown)).U8(0);
        }
        else if(NativeFirstLoginLayout)
        {
            // 首登 1/4：town 38 之后是 U32 0 + 数量 + 已完成键。
            // 再登布局才是 38 00 01 1F。两种混用时客户端在首登位置读到数量 0，以为教程没完成，进城后自动开教程副本 7115。
            writer.U32(0).U32(initialTown).Raw(new byte[12]).U8(town).U32(0);
            if(character.TutorialDone)writer.U8(3).U8(1).U8(30).U8(31);else writer.U8(0);
            return writer.U16(0).U16(0).U8(0).U16(0).U8(0).Bytes();
        }
        else writer.U32(0).U32(initialTown).Raw(new byte[12]).U8(town).U8(0);
        if(character.TutorialDone)writer.U8(1).U8(31);else writer.U8(0);
        // Legacy profiles retain their direct-town policy. Native opening
        // profiles project the persisted pending/completed state instead.
        return writer.U16(0).U16(0).U8(0).U16(0).U8(0).Bytes();
    }
    public static byte[] Level(LocalCharacterView character)
    {Validate(character);return new PacketWriter(4).U32(character.Level).Bytes();}
    public static byte[] Mode0(LocalCharacterView character)=>Mode0(character,false);
    // 原生 N2 Mode0：
    // hdr5 + 140B 状态 + id + 名字 + job/grow/level/0/0 + 外观行数及各行 + 角色尾部。
    // 未打补丁客户端没有 SceneRaw71/Absent 桩，不能收 S9A1 的 71B 头和 14 槽摘要。
    private static readonly byte[] NativeMode0Tail=NativeTail(126,(94,8),(102,1));
    // 原生 N2 Mode1：hdr5 + 21B + id + U64 经验 + U32(89)+89B 属性 + mask + 行数 + 装备行 + 26B + 两页技能 + 尾。
    // 装备行后 26 字节中的 +9/+13 为名称装饰卡模板和到期秒，技能页后的尾部首字节为穿戴宠物等级。
    private static readonly byte[] NativeMode1Tail=NativeTail(22);
    private static byte[] NativeTail(int length,params (int Offset,byte Value)[] values)
    {var tail=new byte[length];foreach(var (offset,value) in values)tail[offset]=value;return tail;}
    private static void NativeAppearance(PacketWriter writer,LocalCharacterView character,bool town=false)
    {
        var tag=town?character.NameTag:null;
        // Mode0/Mode2 摘要没有剩余时间字段；过期装扮只保留在 Mode1 和物品明细中。
        // 城镇 Mode0 还需要第 13 槽的实物称号。Mode1 只有装备详情时，头顶没有基础动画。
        var worn=Equipment(character).Where(row=>row.Slot==12||town&&row.Slot==13
            ||row.Slot<12&&row.AvatarLifetimeSeconds>=0).ToArray();
        // 城镇显示顺序是武器幻化、武器装扮（10 号槽）、原武器。选角客户端先画 10 号槽，有幻化时不能下发武器装扮。
        if(!town&&character.WeaponSkin!=0&&worn.Any(row=>row.Slot==12))worn=worn.Where(row=>row.Slot!=10).ToArray();
        writer.U8(checked((byte)(worn.Length+(tag is null?0:1))));
        foreach(var row in worn)
        {
            // 选角没有城镇 Mode0 的武器皮肤字段，也没有进城后的装扮详情。
            // 仅替换预览模板，不新增槽位；进城、检查装备和实际穿戴仍使用原件。
            var preview=row switch
            {
                {Slot:12} when !town&&character.WeaponSkin!=0=>row with {TemplateId=character.WeaponSkin},
                {LinkedTemplateId:>0}=>row with {TemplateId=row.LinkedTemplateId,LinkedTemplateId=0},
                _=>row
            };
            LocalEquipmentPackets.WriteNativeSummary(writer,preview);
        }
        // 3060 121438 Mode0 adds one 25-byte slot30 summary, without the expiry.
        if(tag is not null)LocalEquipmentPackets.WriteNativeSummary(writer,new(30,tag.TemplateId,1,0,[]));
    }
    private static byte[] NativeMode0(LocalCharacterView character)
    {
        var profile=new byte[140];
        // Mode0 角色块 +0x32：16 字节 GB18030 团名和结尾零，+0x43 已是下一字段。
        CharacterEncoding.GetBytes(character.AdventureName.AsSpan(),profile.AsSpan(0x32,16));
        // 100CN N2 Mode0 reads 140 bytes at 0376BFE8, then the weapon appearance
        // from profile + 0x78 at 0376D3CF. The equipped weapon row remains intact.
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(profile.AsSpan(120,4),character.WeaponSkin);
        if(character.Privilege)profile[0x62]=1;
        // 最后三字节与 N2070 相同，换图和重登后由这里恢复刻印阶段。
        for(int i=0;i<3;i++)profile[137+i]=character.OzmaPatterns[i];
        if(character.UniqueAvatarAction is {} action)
        {
            if(action.Action is <1 or >3||action.Kind>31)throw new ProtocolException("Invalid native unique avatar action");
            profile[131]=action.Action;profile[132]=action.Kind;
        }
        var writer=new PacketWriter(1024).U8(0).U16(1).U8(character.ServerGroup).U8(character.Channel).Raw(profile);
        String(writer.U16(character.Id),character.Name).U8(character.Job).U8(character.GrowType).U8(character.Level).U8(0).U8(0);
        NativeAppearance(writer,character,true);
        // 变身形态偏移从最后一行结束处计算，与外观数量及染色长度无关。
        var tail=(byte[])NativeMode0Tail.Clone();
        // 100CN 角色外观尾：宠物标识、名称和可见位之后，+43 为网吧，+44 为黑钻。
        // 实际拼包在 +43 前插入宠物名，标志位随之平移。
        tail[44]=character.BlackDiamond?(byte)1:(byte)0;
        // 外观行结束后，客户端把这两个 U32 分别写入角色 +0x3F0 / +0x3F8。小组列表不会写回本人。
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(25,4),character.GuildId);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(29,4),character.SmallGroupId);
        // 3060 121438: the locked style is FF at +108, six bytes after the
        // +102 return-user flag (90CN subtype0: U16/U8/U16 channel fields).
        // The selected page follows the saved entitlement even with a pet name.
        tail[108]=character.SkillStyle;
        tail[94]=character.DisplayFlags;
        // 冒险团等级 U32 之后是心情 U16，再后面是技能页。
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(tail.AsSpan(106,2),character.Mood);
        // +102 是冒险团等级 U32，客户端收到后会覆盖 Mode1 的值；只刷新外观时写 1 会丢掉四维加成。
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(102,4),Math.Max(1,character.AdventureLevel));
        tail[66]=character.ExpertJob;System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(67,4),character.ExpertJobExperience);
        if(character.Disguise is {} disguise)
        {tail[71]=disguise.Kind;System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(72,4),disguise.TemplateId);}
        // 3060 145343 第1522/1628行，外观行之后 +34 是宠物模板、昵称块和存活标志。
        // 先写其后的变身等固定字段，再插入变长昵称，避免尾部偏移被覆盖。
        if(character.Pet is {TownDisplay:true,RemainingSeconds:not 0} pet)
            return writer.Raw(tail.AsSpan(0,34))
                .U32(character.PetSkin is {RemainingSeconds:not 0} skin?skin.TemplateId:pet.TemplateId)
                .Block(CharacterEncoding.GetBytes(pet.Name)).U8(1).Raw(tail.AsSpan(43)).Bytes();
        return writer.Raw(tail).Bytes();
    }
    private static byte[] NativeMode1(LocalCharacterView character)
    {
        // Native mode 1 carries the proficiency level at +7 and within-level XP at +11.
        var writer=new PacketWriter(8192).U8(1).U16(1).U8(character.ServerGroup).U8(character.Channel)
            .U16(0).U32(character.Proficiency.Level).U64(character.Proficiency.Experience)
            // 3060 fin-create #571/601 -> #726: only byte +24 of Mode1 changes
            // when the opening finishes. Keep actor ID at +26 and XP at +28.
            .Raw(new byte[5]).U8(character.TutorialDone?(byte)1:(byte)0).U8(0)
            .U16(character.Id).U64(character.ActorExperience).U32(89).Raw(character.Stats.AsSpan(0,89).ToArray()).U8(character.EquipmentSlotMask);
        NativeActorDetail(writer,character,includeBuff:true);
        return writer.U8(character.Pet?.Level??0).Raw(NativeMode1Tail.AsSpan(1,9))
            // 冒险团等级：客户端按它给本体加四维，写成 1 就没有加成。
            .U32(Math.Max(1,character.AdventureLevel)).Raw(NativeMode1Tail.AsSpan(14)).Bytes();
    }
    // 37.9.13 的 N2/3：03764BB0 读完 5 字节头后，0376ED10 只复制 13 字节便按 U16 找角色。
    // 不能套用另一版的 27 字节前缀，否则偏移 18 读出 actor=0，在 0376F025 崩溃。
    private static byte[] NativeMode3(LocalCharacterView character)
    {
        var writer=new PacketWriter(8192).U8(3).U16(1).U8(character.ServerGroup).U8(character.Channel)
            .U32(Math.Max(1,character.AdventureLevel)).Raw(new byte[7]).U8(character.TutorialDone?(byte)1:(byte)0).U8(0)
            // +18 角色、+20 经验、+28 属性长度，属性后是装备掩码和行数。
            .U16(character.Id).U64(character.ActorExperience).U32(StatsBytes).Raw(character.Stats).U8(character.EquipmentSlotMask);
        NativeActorDetail(writer,character,includeBuff:false);
        return writer.U8(character.Pet?.Level??0)
            // 037661E0：三个 U32、四个 U8、U8 数量；之后 U32。
            .Raw(new byte[17]).U32(0)
            // 037681E0 调用 04FD2A50：即使字符串为空也必须有 U32 长度。之后是三个空列表。
            .U16(0).U32(0).U32(0).U8(0).U8(0)
            .U32(0).U8(0).U8(0).Bytes();
    }
    private static void NativeActorDetail(PacketWriter writer,LocalCharacterView character,bool includeBuff)
    {
        var worn=Equipment(character);
        writer.U8(checked((byte)(worn.Count+(character.Pet is null?0:1)+(character.PetSkin is null?0:1)+(character.NameTag is null?0:1)+character.Talismans.Count)));
        foreach(var row in worn)writer.Raw(LocalEquipmentPackets.NativeActorRow(row));
        if(character.Pet is {} pet)writer.Raw(LocalEquipmentPackets.NativeActorCreature(pet,26));
        if(character.NameTag is {} tag)writer.Raw(LocalEquipmentPackets.NativeActorNameTag(tag));
        if(character.PetSkin is {} skin)writer.Raw(LocalEquipmentPackets.NativeActorCreature(skin,33));
        foreach(var stone in character.Talismans.OrderBy(t=>t.Slot))writer.Raw(LocalEquipmentPackets.NativeActorTalisman(stone));
        // Both skill groups are preceded by their selected page (90CN subtype1,
        // 115 TownSlayerStats). The unexpanded 100 client receives zero here.
        // 装备行之后依次是 U32 克隆称号、U8 符文数量及各 U32 符文模板。
        int runes=character.SocketedRunes.Count;
        while(runes>0&&character.SocketedRunes[runes-1]==0)runes--;
        writer.U32(character.CloneTitle).U8(checked((byte)runes));
        for(int i=0;i<runes;i++)writer.U32(character.SocketedRunes[i]);
        // 0340B20B 先清空客户端的佩戴玉石，0340B21F 再按行读 U8 槽位、U32 编号和 16 字节词条，最后重算属性。
        // 写 0 行等于把玉石属性全部卸掉。
        writer.U8(checked((byte)character.Jades.Count));
        foreach(var jade in character.Jades)writer.U8(jade.Slot).U32(jade.TemplateId).Raw(jade.Options);
        // 0376AA50 → 03769BE0 仅在 Mode1 读取技能和登记行数。部位由 N1360/1361 按当前实例位置恢复。
        if(includeBuff)writer.U16(character.BuffSkill).U8(0);
        if(character.NameTag is {} status)
            writer.Raw(LocalEquipmentPackets.NameTagStatus(status)).Raw(new byte[8]);
        else writer.Raw(new byte[16]);
        writer.U8(character.SkillStyle==255?(byte)0:character.SkillStyle);
        for(int tree=0;tree<2;tree++)
        {var skills=tree==0?character.Skills:character.SecondSkills??character.Skills;
            writer.U8((byte)skills.Count);foreach(var skill in skills.OrderBy(s=>s.Id))writer.U16(skill.Id).U8(skill.Level);}
    }
    public static byte[] Mode0(LocalCharacterView character,bool nativeTownProfile140)
    {
        Validate(character);
        if(Native.NativeGameCodec.Enabled)return NativeMode0(character);
        var writer=new PacketWriter(1024).U8(0).U16(1).U8(character.ServerGroup).U8(character.Channel);
        // AF044 03750C6D copies raw[10] to player info+4DC: the reservation
        // event flag, not character level. 039F845D rejects class tickets when
        // it is positive. Ordinary characters have no reservation entitlement.
        if(character.UniqueAvatarAction is {} action&&(action.Action is <1 or >3||action.Kind>31||!nativeTownProfile140))
            throw new ProtocolException("Unique avatar action requires a matching native140 town profile");
        var raw=new byte[nativeTownProfile140?140:71];raw[7]=1;raw[44]=1;Array.Fill(raw,(byte)255,67,4);
        if(nativeTownProfile140){raw[131]=character.UniqueAvatarAction?.Action??1;raw[132]=character.UniqueAvatarAction?.Kind??0;}
        String(writer.Raw(raw).U16(character.Id),character.Name).U8(character.Job).U8(character.GrowType)
            .U8(character.Level).Raw(new byte[3]);
        writer.U8(14);
        for(byte slot=0;slot<14;slot++)
        {
            if(Equipment(character).SingleOrDefault(row=>row.Slot==slot) is {} row)writer.Raw(LocalEquipmentPackets.Summary(row));
            else writer.U8(slot).U32(uint.MaxValue).U32(0).U8(0).U32(0).U32(0).U8(0);
        }
        writer.U32(character.NameTag?.TemplateId??0).U32(character.NameTag?.ExpiresAt??0)
            .U32(uint.MaxValue).U32(uint.MaxValue).U8(0).U32(0).U8(0);
        // Pinned100 3749D90 consumes the optional town pet template, bounded name and actual alive flag.
        var pet=character.Pet;writer.U32(pet is {TownDisplay:true}?(character.PetSkin is {RemainingSeconds:not 0} skin?skin.TemplateId:pet.TemplateId):0)
            .Block(pet is {TownDisplay:true}?CharacterEncoding.GetBytes(pet.Name):[]).U8(pet is null?(byte)0:(byte)1)
            .U8(0).U8(0).U32(0).U32(0).U32(0).U32(1)
            .Raw(new byte[8])
            // 0374BD8E/98 -> temporary profile+4A8/+4AC. The accepted Legacy71
            // SceneCompatSites entry AA1E is Absent16 and consumes no bytes.
            // BDC9/BDE3 consume U32/U16 after the form, not before it.
            .U8(character.Disguise?.Kind??0).U32(character.Disguise?.TemplateId??0).U32(0).U16(0);
        // Native37509A5 reads this separate town-bar percentage into info+43C.
        // The town HUD uses it for both strips; the dungeon HUD reads separate
        // actor HP/MP getters. Preserve the owner's existing condition percent
        // (stat byte84), rather than initializing the town cache to zero.
        return writer.U32(0).U64(0).U8(6).U32(0).U8(character.Stats[84]).U16(0).U8(0).U16(0).U8(0)
            .U16(0).U8(character.SkillStyle).U8(0).U32(0).Bytes();
    }
    public static byte[] Mode1(LocalCharacterView character,bool full=false)
    {
        Validate(character);
        if(Native.NativeGameCodec.Enabled)return NativeMode1(character);
        var writer=new PacketWriter(8192).U8(1).U16(1).U8(character.ServerGroup).U8(character.Channel).Raw(new byte[16])
            .U16(character.Id).U64(character.ActorExperience).U32(StatsBytes).Raw(character.Stats).U8(character.EquipmentSlotMask);
        EquipmentRows(writer,full?Equipment(character):[],full?character.Pet:null,full?character.PetSkin:null);
        // 0374CEE0 reads the selected BUFF skill and an equipment-row count here.
        // This is not an actor binding ID; full only controls the worn rows above.
        // Native0374B1C0 is the slot30 NameTag endpoint, not a pet template/serial pair.
        writer.U16(character.BuffSkill).U8(0).U32(character.NameTag?.TemplateId??0).U32(character.NameTag?.ExpiresAt??0).U8(character.SkillStyle);
        // Both native actor trees use their own learned set; shortcut slots are in the separate noti19 protobuf.
        for(int tree=0;tree<2;tree++)
        {var skills=tree==0?character.Skills:character.SecondSkills??character.Skills;
            writer.U8((byte)skills.Count);foreach(var skill in skills.OrderBy(s=>s.Id))writer.U16(skill.Id).U8(skill.Level);}
        return writer.U8(character.Pet?.Level??0).Raw(new byte[5]).U32(0).U32(0).U32(0).U8(0).U8(0).Bytes();
    }
    public static byte[] Mode3(LocalCharacterView character)
    {
        Validate(character);if(Native.NativeGameCodec.Enabled)return NativeMode3(character);
        var writer=new PacketWriter(8192).U8(3).U16(1).U8(character.ServerGroup).U8(character.Channel).Raw(new byte[8])
            .U16(character.Id).U64(character.ActorExperience).U32(StatsBytes).Raw(character.Stats).U8(character.EquipmentSlotMask);
        EquipmentRows(writer,Equipment(character),character.Pet,character.PetSkin);
        return writer.U32(character.NameTag?.TemplateId??0).U32(character.NameTag?.ExpiresAt??0).U8(character.SkillStyle).Raw(new byte[2]).U8(character.Pet?.Level??0)
            .Raw(new byte[12]).Raw(new byte[5]).U32(0).U16(0).U32(0).U32(0).U8(0)
            .U8(0).U32(0).U8(0).U8(0).Bytes();
    }
    // 武器单独存放在 Weapon；Worn 里只有时装等时不能丢掉武器，否则客户端拿到
    // "有武器装扮无武器"的外观，进城后崩溃。
    private static IReadOnlyList<LocalEquipmentView> Equipment(LocalCharacterView character)
    {
        var rows=character.Worn.ToList();
        if(rows.All(row=>row.Slot!=12) && character.Weapon is {} weapon)
            rows.Add(new(12,weapon.TemplateId,weapon.QualitySeed,weapon.Durability,new byte[119]));
        return rows.OrderBy(row=>row.Slot).ToArray();
    }
    private static void EquipmentRows(PacketWriter writer,IReadOnlyList<LocalEquipmentView> worn,LocalCreatureView? pet=null,LocalCreatureView? skin=null)
    {
        writer.U8(checked((byte)(worn.Count+(pet is null?0:1)+(skin is null?0:1))));
        foreach(var row in worn)writer.Raw(LocalEquipmentPackets.ActorRow(row));
        if(pet is not null)writer.Raw(LocalEquipmentPackets.ActorCreature(pet));
        if(skin is not null)writer.Raw(LocalEquipmentPackets.ActorCreature(skin,33));
        writer.U32(0);
    }
    // 首登模式：
    //   登录投影 0/22 = id x y 方向00 U16 0；0/23、0/24 方向 00、区域状态 01。
    //   之后走动（1/36）回的 0/23、0/24 方向照常、区域状态仍是 01。
    // 再登模式才是 方向05 / U16 100 / 状态 00。首登模式下若发再登字节，
    // 进城后会被关在赛利亚房间出不去。
    public static bool NativeFirstLogin=>NativeFirstLoginLayout;
    private static byte AreaStateOf(LocalCharacterView character)=>NativeFirstLoginLayout?(byte)1:character.AreaState;
    public static byte[] Position(LocalCharacterView character,bool login=false)
    {
        Validate(character);
        if(login&&NativeFirstLoginLayout)return new PacketWriter(9).U16(character.Id).U16(character.X).U16(character.Y).U8(0).U16(0).Bytes();
        return new PacketWriter(9).U16(character.Id).U16(character.X).U16(character.Y).U8(character.Direction).U16(100).Bytes();
    }
    public static byte[] Area(LocalCharacterView character,bool login=false)
    {Validate(character);return new PacketWriter(13).U16(character.Id).U32(character.Town).U8(character.Area).U16(character.X).U16(character.Y)
        .U8(login&&NativeFirstLoginLayout?(byte)0:character.Direction).U8(AreaStateOf(character)).Bytes();}
    public static byte[] Town(LocalCharacterView character,bool login=false)
    {
        Validate(character);
        // 原生 0/24：town 是 U32（补丁客户端靠 TownByte 桩读 1 字节），末尾多一个固定 U8(1)。
        if(Native.NativeGameCodec.Enabled)
            return new PacketWriter(16).U32(character.Town).U8(character.Area).U16(1).U16(character.Id).U16(character.X).U16(character.Y)
                .U8(login&&NativeFirstLoginLayout?(byte)0:character.Direction).U8(AreaStateOf(character)).U8(1).Bytes();
        return new PacketWriter(12).U8(character.Town).U8(character.Area).U16(1).U16(character.Id).U16(character.X).U16(character.Y).U8(character.Direction).U8(character.AreaState).Bytes();
    }
    public static byte[] Fatigue(LocalCharacterView character)
    {Validate(character);return new PacketWriter(10).U16(character.FatigueUsed).U16(character.FatigueLimit).U16(0).U16(0).U16(0).Bytes();}
}
