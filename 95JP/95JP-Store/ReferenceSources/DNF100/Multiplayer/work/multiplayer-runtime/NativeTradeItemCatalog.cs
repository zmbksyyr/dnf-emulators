using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dnf100.Multiplayer.Raids;
using PvfLib;

namespace Dnf100.Multiplayer;

internal sealed record NativeTradeItemDefinition(int Item,byte Kind,string Attach,bool Instance,int StackLimit,bool Lifetime,bool Rental,bool AccountCommon,string Resource,string ResourceHash,object Native,int TradeLimitMax=0,byte DefaultList=0,int FixedStackExpiry=0);
internal sealed record NativeAuctionMailAttachment(int Type,string Kind,int Value,int Durability,int Seal,int Option,int Expires,
    int Marker,int PetHandle,string Core,string Detail,string Extra);

// Native PVF and native item builders are authoritative; the 95 catalog and its 123-byte item rows are not used here.
internal sealed class NativeTradeItemCatalog : IDisposable
{
    private const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    private readonly PvfArchive archive;
    private readonly object catalog;
    private readonly Type coreType,metadataType;
    private readonly MethodInfo resolve,fromBytes,metadata,buildRow,buildMailAttachment,mailKind;
    private readonly MethodInfo createTargetReward,serializeCore;
    private readonly PropertyInfo customAbilities;
    private readonly ConstructorInfo customAbilitiesConstructor;
    private readonly object dungeonDrop;
    private readonly Dictionary<int,NativeTradeItemDefinition> definitions=[];
    private OzmaRaidDefinition? ozmaRaid;
    private OzmaRewardCards100? ozmaRewardCards;
    private PreyRaidDefinition100? preyRaid;
    private PreyFlightProjection100? preyNavigation;
    private SiroccoRaidStart100? siroccoStart;
    private SiroccoRewards100? siroccoRewards;
    private SiroccoRewards100? siroccoHardRewards;
    private SiroccoHardCombatPlan100? siroccoHardCombat;
    private ImmutableDictionary<int,NativeRaidLayout>? preyCombatLayouts;
    private readonly Dictionary<byte,ImmutableDictionary<(int Dungeon,int Maze),NativeRaidLayout>> lateRaidCombatLayouts=[];
    private FiendwarScript? fiendwarRaid;
    internal string PvfSha256 {get;}

    internal NativeTradeItemCatalog(string directory)
    {
        if(!Path.IsPathFullyQualified(directory))throw new ArgumentException("Absolute native PVF directory required");
        string pvf=Path.Combine(directory,"Script.pvf"),sk=Path.Combine(directory,"sk.dat"),profilePath=Path.Combine(directory,"pvf-codec.local.json");
        using var profile=JsonDocument.Parse(File.ReadAllText(profilePath));
        using var rsa=RSA.Create();rsa.ImportFromPem(profile.RootElement.GetProperty("RsaPrivateKeyPem").GetString()!);
        var encrypted=File.ReadAllBytes(sk);using var stream=new MemoryStream();int block=rsa.KeySize/8;
        if(encrypted.Length%block!=0)throw new InvalidDataException("Native PVF key envelope differs");
        for(int i=0;i<encrypted.Length;i+=block){var plain=rsa.Decrypt(encrypted.AsSpan(i,block),RSAEncryptionPadding.Pkcs1);stream.Write(plain);CryptographicOperations.ZeroMemory(plain);}
        var keys=stream.ToArray();byte[]? tableKey=null;
        try
        {
            using(var aes=Aes.Create()){
                tableKey=Convert.FromHexString(profile.RootElement.GetProperty("TableCipherKeyHex").GetString()!);aes.Key=tableKey;
                int length=keys.Length&-256;if(length>0){var plain=aes.DecryptCbc(keys.AsSpan(0,length),new byte[16],PaddingMode.None);plain.CopyTo(keys,0);CryptographicOperations.ZeroMemory(plain);}
            }
            var bytes=File.ReadAllBytes(pvf);PvfSha256=Convert.ToHexStringLower(SHA256.HashData(bytes));int segments=(bytes.Length+10485760-1)/10485760;
            if(keys.Length!=segments*32)throw new InvalidDataException("Native PVF segment key count differs");
            for(int i=0;i<segments;i++){using var aes=Aes.Create();aes.Key=keys.AsSpan(i*32,32).ToArray();aes.DecryptCbc(bytes.AsSpan(i*10485760,10240),new byte[16],PaddingMode.None).CopyTo(bytes,i*10485760);}
            archive=(PvfArchive)typeof(PvfArchive).GetMethod("OpenCore",Flags)!.Invoke(null,[bytes,PvfArchiveProfile.Cn20210930])!;
        }
        finally{CryptographicOperations.ZeroMemory(keys);if(tableKey is not null)CryptographicOperations.ZeroMemory(tableKey);}
        try
        {
            var assembly=Assembly.Load("DfoServer");var type=assembly.GetType("DfoServer.Game.Inventory.Client100OrdinaryItemMetadataCatalog",true)!;
            catalog=type.GetConstructor(Flags,null,[typeof(PvfArchive)],null)!.Invoke([archive]);resolve=type.GetMethod("Resolve",Flags)!;
            var definition=assembly.GetType("DfoServer.Game.Inventory.Client100OrdinaryItemDefinition",true)!;
            metadataType=assembly.GetType("DfoServer.Game.Inventory.ItemMetadata",true)!;
            metadata=definition.GetMethods(Flags).Single(m=>m.ReturnType==metadataType&&m.GetParameters().Length==0);
            coreType=assembly.GetType("DfoServer.Game.Inventory.ItemCore",true)!;fromBytes=coreType.GetMethod("FromBytes",Flags,null,[typeof(byte[])],null)!;
            customAbilities=coreType.GetProperty("CustomAbilities",Flags)!;
            customAbilitiesConstructor=customAbilities.PropertyType.GetConstructor(Flags,null,[typeof(byte[])],null)
                ??throw new NotSupportedException("Native custom-ability constructor unavailable");
            createTargetReward=definition.GetMethod("CreateTargetReward",Flags)!;
            serializeCore=coreType.GetMethod("ToBytes",Flags,Type.EmptyTypes)!;
            dungeonDrop=Enum.Parse(createTargetReward.GetParameters()[1].ParameterType,"DungeonDrop");
            var builder=assembly.GetType("DfoServer.Network.Builders.Client100MainItemListBodyBuilder",true)!;
            buildRow=builder.GetMethods(Flags).Single(m=>m.ReturnType==typeof(byte[])&&m.GetParameters().Select(p=>p.ParameterType).SequenceEqual([typeof(short),coreType,metadataType]));
            var mail=assembly.GetType("DfoServer.Game.Mailbox.Client100MailboxAttachmentCodec",true)!;
            buildMailAttachment=mail.GetMethods(Flags).Single(m=>m.ReturnType.Name=="MailboxSendAttachmentRequest"&&
                m.GetParameters().Select(p=>p.ParameterType).Take(3).SequenceEqual([coreType,definition,typeof(int)]));
            var mailCore=assembly.GetType("DfoServer.Game.Mailbox.MailboxItemCoreCodec",true)!;
            mailKind=mailCore.GetMethods(Flags).Single(m=>m.ReturnType==typeof(string)&&m.GetParameters().Select(p=>p.ParameterType).SequenceEqual([coreType]));
        }
        catch{archive.Dispose();throw;}
    }

    internal NativeTradeItemDefinition Resolve(int item)
    {
        lock(definitions)
        {
            if(definitions.TryGetValue(item,out var cached))return cached;
            var native=resolve.Invoke(catalog,[item])!;T Get<T>(string name)=>(T)native.GetType().GetProperty(name,Flags)!.GetValue(native)!;
            var result=new NativeTradeItemDefinition(Get<int>("ItemId"),Get<byte>("CoreKind"),Get<string>("AttachType"),Get<bool>("IsInstanceItem"),Get<int>("EffectiveStackLimit"),Get<bool>("HasLifetimeRestriction"),Get<int>("TargetRentalService")!=0,Get<bool>("StackInAccountCommonInventory"),Get<string>("PvfFilePath"),Get<string>("RawSha256"),native,Get<int>("TargetTradeLimitMax"),Convert.ToByte(Get<object>("DefaultInventoryList")));
            if(result.Item!=item||result.StackLimit<=0)throw new InvalidDataException("Native item definition differs");
            if(result.Lifetime&&!result.Instance&&result.Kind is 2 or 3 or 4)
                result=result with{FixedStackExpiry=ReadFixedStackExpiry(result)};
            definitions[item]=result;
            return result;
        }
    }

    private int ReadFixedStackExpiry(NativeTradeItemDefinition item)
    {
        var tags=archive.ReadScriptTokens(item.Resource).Where(token=>token.Type==3).Select(token=>token.StringValue)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(!tags.Contains("[expiration date]")||tags.Overlaps(["[period]","[usable period]","[daily delete item]",
            "[weekly delete item]","[monthly delete item]","[fatiguetime monthly delete]","[equipment duration]"]))return 0;
        var itemMetadata=metadata.Invoke(item.Native,null)!;
        var project=(Func<int,int>?)metadataType.GetProperty("TargetExpiryProjection",Flags)?.GetValue(itemMetadata);
        return project?.Invoke(-1)??0;
    }

    internal byte[] MainRow(short slot,byte[] core,byte[]? variants=null)
    {
        var (native,definition)=DecodeCore(core,variants);
        return (byte[])buildRow.Invoke(null,[slot,native,metadata.Invoke(definition.Native,null)!])!;
    }

    internal int AuctionPriceFloor(int item)
    {
        var tokens=archive.ReadScriptTokens(Resolve(item).Resource).ToArray();
        int price=Array.FindIndex(tokens,token=>token.Type==3&&
            string.Equals(token.StringValue,"[price]",StringComparison.OrdinalIgnoreCase));
        return price>=0&&price+1<tokens.Length&&tokens[price+1].Type==0
            ?Math.Max(1,tokens[price+1].Value):1;
    }

    internal NativeAuctionMailAttachment MailAttachment(byte[] core,byte[]? variants,int quantity)
    {
        var (native,definition)=DecodeCore(core,variants);
        object mail;
        try {mail=buildMailAttachment.Invoke(null,[native,definition.Native,quantity,null])!;}
        catch(TargetInvocationException e)when(e.InnerException is InvalidDataException or ArgumentException or NotSupportedException)
        {throw new InvalidDataException("Native mailbox cannot preserve this escrow item",e.InnerException);}
        var built=Field<byte[]>("ItemCoreData");
        if(!built.AsSpan().SequenceEqual(core)||Field<int>("ItemCount")!=quantity||Field<int>("ItemId")!=definition.Item)
            throw new InvalidDataException("The native mailbox would change the escrow item");
        return new(Convert.ToInt32(Field<object>("ItemType")),(string)mailKind.Invoke(null,[native])!,
            Field<int>("InstanceValue"),Field<int>("Durability"),Field<int>("SealFlag"),Field<int>("OptionValue"),
            Field<int>("ExpireTime"),Field<int>("Marker16"),Field<int>("PetSerialOrHandle"),
            Convert.ToHexStringLower(built),Field<string>("DetailJson"),Field<string>("ExtraJson"));

        T Field<T>(string name)=>(T)mail.GetType().GetProperty(name,Flags)!.GetValue(mail)!;
    }

    internal NativeAuctionMailAttachment StackRewardAttachment(int template,int quantity)
    {
        var item=Resolve(template);
        if(item.Kind!=2||item.Instance||item.Lifetime||item.Rental||quantity<=0||quantity>item.StackLimit)
            throw new InvalidDataException("Raid prize requires a native stackable reward definition");
        var create=coreType.GetMethod("Create",Flags,null,[typeof(byte),typeof(int)],null)!;
        var core=create.Invoke(null,[item.Kind,item.Item])!;
        coreType.GetProperty("Value",Flags)!.SetValue(core,quantity);
        byte[] bytes=(byte[])coreType.GetMethod("ToBytes",Flags,Type.EmptyTypes)!.Invoke(core,null)!;
        return MailAttachment(bytes,null,quantity);
    }

    internal byte[] DungeonRewardCore(NativeTradeItemDefinition definition,int quantity)
    {
        if(quantity<=0||quantity>definition.StackLimit||definition.Instance&&quantity!=1||definition.Lifetime||definition.Rental)
            throw new InvalidDataException("Raid award cannot create the frozen native reward quantity");
        var grant=createTargetReward.Invoke(definition.Native,[quantity,dungeonDrop,-1,(ushort)0,0])!;
        object core=grant.GetType().GetProperty("Core",Flags)!.GetValue(grant)!;
        var result=(byte[])serializeCore.Invoke(core,null)!;
        if(result.Length!=99||result[0]!=definition.Kind||
           BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(1))!=definition.Item||
           !definition.Instance&&BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(5))!=quantity)
            throw new InvalidDataException("Raid award core differs from the native reward definition");
        return result;
    }

    internal (int Price,int Limit,byte[] Core)? RaidShopPotion(string resource,int item,int quantity,DateTimeOffset now)
    {
        var shop=RaidTokens(resource);
        int start=Array.FindIndex(shop,t=>t.StringValue=="[item list]");
        int end=Array.FindIndex(shop,t=>t.StringValue=="[/item list]");
        if(start<0||end<=start||!shop[(start+1)..end].Any(t=>t.Type==0&&t.Value==item))return null;
        var definition=Resolve(item);
        var tokens=RaidTokens(definition.Resource);
        int Number(string tag)
        {
            int index=Array.FindIndex(tokens,t=>t.StringValue==tag);
            return index>=0&&index+1<tokens.Length&&tokens[index+1].Type==0?tokens[index+1].Value:-1;
        }
        int price=Number("[price]"),limit=Number("[stack limit]"),weekday=Number("[weekly delete item]");
        if(definition.Kind!=2||definition.Instance||definition.Rental||price<=0||weekday is <0 or >6||
           quantity<1||quantity>limit)return null;
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var expiry=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset)
            .AddDays((weekday-(int)local.DayOfWeek+7)%7);
        if(expiry<=local)expiry=expiry.AddDays(7);
        var reason=Enum.Parse(createTargetReward.GetParameters()[1].ParameterType,"NpcShopPurchase");
        var grant=createTargetReward.Invoke(definition.Native,[quantity,reason,-1,(ushort)0,0])!;
        var bytes=(byte[])serializeCore.Invoke(grant.GetType().GetProperty("Core",Flags)!.GetValue(grant),null)!;
        if(bytes.Length!=99||bytes[0]!=definition.Kind||BitConverter.ToInt32(bytes,1)!=item||BitConverter.ToInt32(bytes,5)!=quantity)
            throw new InvalidDataException("Unexpected native shop item");
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(41),checked((int)expiry.ToUnixTimeSeconds()));
        return (price,limit,bytes);
    }

    internal OzmaBiddingRules ReadOzmaBiddingRules()
    {
        const string directory="contents/2021/ozma_raid/etc/";
        return OzmaBiddingRules.Read(RaidTokens(OzmaRaidDefinition.Script),archive.GetFileContent(directory+"biddingsystem.cos"),
            template=>RaidTokens(Resolve(template).Resource));
    }

    internal SiroccoRewards100 ReadSiroccoRewards(bool hard=false)
    {
        lock(definitions)
        {
            ref var cached=ref (hard?ref siroccoHardRewards:ref siroccoRewards);
            return cached??=new(hard?ReadSiroccoStart().HardPhases:ReadSiroccoStart().OrdinaryPhases,
                template=>RaidTokens(Resolve(template).Resource),RaidTokens("etc/raid/raidrewardlimit.etc"));
        }
    }

    internal OzmaRaidDefinition ReadOzmaRaid()
    {
        lock(definitions)
            return ozmaRaid??=OzmaRaidDefinition.Read(RaidTokens(OzmaRaidDefinition.Script),RaidTokens(OzmaRaidDefinition.Script+".symbol"),
                new Cn20210930WorldResourceReader(archive));
    }

    internal OzmaRewardCards100 ReadOzmaRewardCards()
    {
        lock(definitions)
            return ozmaRewardCards??=OzmaRewardCards100.Read(ReadOzmaRaid(),
                template=>RaidTokens(Resolve(template).Resource),RaidTokens("etc/raid/raidrewardlimit.etc"));
    }

    internal PreyRaidDefinition100 ReadPreyRaid()
    {
        lock(definitions)
        {
            if(preyRaid is {} current)return current;
            string script=RaidResourceTokens.ResolveIndexedScript(archive.GetFileContent("etc/raid/raid.lst"),RaidClient100Definition.PreyRaid.Type);
            if(script!=PreyRaidDefinition100.Script)throw new InvalidDataException("CN100 Prey index resolves outside its ordinary raid resource");
            return preyRaid=PreyRaidDefinition100.Read(RaidTokens(script));
        }
    }

    internal FiendwarScript ReadFiendwarRaid()
    {
        lock(definitions)
        {
            if(fiendwarRaid is {} current)return current;
            string path=RaidResourceTokens.ResolveIndexedScript(archive.GetFileContent("etc/raid/raid.lst"),RaidClient100Definition.Fiendwar.Type);
            var tokens=RaidTokens(path);var symbols=RaidTokens(path+".symbol");
            var script=FiendwarScript.Parse(path,tokens,symbols,RaidResourceTokens.Resolver(tokens,symbols));
            if(!script.Script.Issues.IsEmpty)throw new InvalidDataException($"CN100 Fiendwar resource {script.Script.Issues[0]}");
            return fiendwarRaid=script;
        }
    }

    internal RaidCampRoute100 ReadTeamRaidCamp(RaidClient100Definition definition)
    {
        var camp=definition.Channel switch{
            45=>ReadFiendwarRaid().Script.WaitingRoom,
            50=>ReadPreyRaid().Camp,
            67=>new RaidWaitingRoom(83,1),
            76=>new RaidWaitingRoom(98,1),
            _=>null};
        return RaidCampRoute100.Read(new Cn20210930WorldResourceReader(archive),definition,
            camp??throw new InvalidDataException("Raid does not have an indexed ordinary team camp"));
    }

    internal RaidCampRoute100 ReadSiroccoGuideCamp()=>RaidCampRoute100.Read(new Cn20210930WorldResourceReader(archive),
        RaidClient100Definition.Sirocco with{Area=1},ReadSiroccoStart().Camp);

    internal NativeRaidLayout ReadSiroccoGuideLayout(int id)
    {
        var reader=new Cn20210930WorldResourceReader(archive);
        var dungeon=reader.ReadDungeon(id);
        if(!dungeon.Document.Source.Path.StartsWith("dungeon/kcontents2/siroco_raid_guide/",StringComparison.Ordinal)||
           !dungeon.Mazes.IsEmpty||dungeon.DesignatedDifficulty is null)
            throw new InvalidDataException("Expected an indexed Sirocco guide route with a designated difficulty");
        var compiler=new NativeRaidRoomCompiler();
        var maze=compiler.ReadFlatMaze(reader,dungeon,out var random);
        return compiler.Compile(reader,dungeon with{Mazes=[maze],Unsupported=[]},maze,
            preserveExternalWarpOperands:true,requireCountedBoss:random is null) with{RandomBoss=random};
    }

    internal NativeRaidLayout ReadOzmaGuideLayout(int id)
    {
        var reader=new Cn20210930WorldResourceReader(archive);
        var dungeon=reader.ReadDungeon(id);
        if(!dungeon.Document.Source.Path.StartsWith("contents/2021/ozma_guide/dungeon/raid/",StringComparison.Ordinal)||
           dungeon.Mazes is not [var maze]||dungeon.DesignatedDifficulty is null)
            throw new InvalidDataException("Expected an authored native Ozma guide route");
        if(id==400001555)
        {
            // Both forms use the same template. Compile the map geometry for the
            // native control and let the original server judge its clear condition.
            var fields=maze.RawFields;
            int first=fields.IndexOf(fields.Single(field=>field.Tag=="[clear condition]"));
            int last=fields.IndexOf(fields.Single(field=>field.Tag=="[/clear condition]"));
            if(last!=first+2||fields[first+1] is not {Tag:"[hunt boss]",Values:[{Type:0,Value:109010898},{Type:0,Value:1}]})
                throw new InvalidDataException("Native Ozma guide final objective changed");
            maze=maze with{RawFields=fields[..first].AddRange(fields[(last+1)..])};
            dungeon=dungeon with{Mazes=[maze]};
        }
        return new NativeRaidRoomCompiler().Compile(reader,dungeon,maze,preserveExternalWarpOperands:true);
    }

    internal HashSet<uint> ReadOzmaGuideTriggerBosses()
    {
        var script=RaidTokens(OzmaRaidDefinition.Script);
        var bosses=new HashSet<uint>();
        bool guide=false;
        for(int i=0;i<script.Length;i++)
        {
            string? tag=script[i].Type==3?script[i].StringValue:null;
            if(string.Equals(tag,"[single raid phase]",StringComparison.OrdinalIgnoreCase))guide=true;
            else if(string.Equals(tag,"[/single raid phase]",StringComparison.OrdinalIgnoreCase))guide=false;
            else if(guide&&string.Equals(tag,"[on kill boss]",StringComparison.OrdinalIgnoreCase)&&
                    i+1<script.Length&&script[i+1] is {Type:0,Value:>0} target)bosses.Add((uint)target.Value);
        }
        if(bosses.Count==0)throw new InvalidDataException("Original Ozma guide is missing authored boss triggers");
        return bosses;
    }

    internal PreyFlightProjection100 ReadPreyNavigation()
    {
        lock(definitions)
            return preyNavigation??=PreyFlightProjection100.Read(RaidTokens(PreyRaidDefinition100.Script+".symbol"));
    }

    internal PreyBoardingMap100 ReadPreyBoarding()=>new(new Cn20210930WorldResourceReader(archive));

    internal SiroccoRaidStart100 ReadSiroccoStart()
    {
        lock(definitions)
        {
            if(siroccoStart is not null)return siroccoStart;
            string path=RaidResourceTokens.ResolveIndexedScript(archive.GetFileContent("etc/raid/raid.lst"),RaidClient100Definition.Sirocco.Type);
            if(path!="etc/raid/siroco/siroco.etc")throw new InvalidDataException("Sirocco does not resolve to its ordinary raid index");
            return siroccoStart=SiroccoRaidStart100.Read(RaidTokens(path),new Cn20210930WorldResourceReader(archive));
        }
    }

    internal ImmutableDictionary<int,NativeRaidLayout> ReadPreyCombatLayouts()
    {
        lock(definitions)
        {
            if(preyCombatLayouts is not null)return preyCombatLayouts;
            var reader=new Cn20210930WorldResourceReader(archive);
            var compiler=new NativeRaidRoomCompiler();
            return preyCombatLayouts=ReadPreyRaid().Phases.SelectMany(phase=>phase.Dungeons).ToImmutableDictionary(definition=>definition.Id,definition=>{
                var dungeon=reader.ReadDungeon(definition.Id);
                if(!dungeon.Document.Source.Path.StartsWith("dungeon/gcontents/190307_prey_raid/",StringComparison.Ordinal)||
                   dungeon.Mazes is not [var maze])throw new InvalidDataException($"Wrong CN100 Prey layout for {definition.Id}");
                var layout=compiler.Compile(reader,dungeon,maze);
                if(layout.Rooms.Any(room=>!room.Resource.StartsWith("map/gcontents/190307_preyraid/dungeon/",StringComparison.Ordinal)))
                    throw new InvalidDataException($"CN100 Prey room escapes its archive directory: {definition.Id}");
                return layout;
            });
        }
    }

    internal ImmutableDictionary<(int Dungeon,int Maze),NativeRaidLayout> ReadLateRaidCombatLayouts(byte channel)
    {
        lock(definitions)
        {
            if(lateRaidCombatLayouts.TryGetValue(channel,out var cached))return cached;
            var ozma=channel==76?ReadOzmaRaid().Phases.SelectMany(phase=>phase.Dungeons).ToDictionary(dungeon=>dungeon.Id):null;
            int[] ids=channel switch
            {
                67=>ReadSiroccoStart().OrdinaryPhases.Concat(ReadSiroccoStart().HardPhases).SelectMany(phase=>phase.Dungeons).ToArray(),
                76=>ozma!.Keys.ToArray(),
                _=>throw new ArgumentOutOfRangeException(nameof(channel))
            };
            var reader=new Cn20210930WorldResourceReader(archive);
            var compiler=new NativeRaidRoomCompiler();
            var result=ImmutableDictionary.CreateBuilder<(int,int),NativeRaidLayout>();
            foreach(int id in ids)
            {
                var dungeon=reader.ReadDungeon(id);
                NativeRaidRandomBoss100? randomBoss=null;
                var tokens=RaidTokens(dungeon.Document.Source.Path);
                int cap=Array.FindIndex(tokens,t=>t.StringValue=="[coin limit]");
                int? coinLimit=cap>=0&&cap+1<tokens.Length&&tokens[cap+1].Type==0?tokens[cap+1].Value:null;
                if(channel==67&&dungeon.Mazes.IsEmpty&&dungeon.Unsupported is [{Code:"maze-missing"}])
                {
                    var flat=compiler.ReadFlatMaze(reader,dungeon,out randomBoss);
                    dungeon=dungeon with{Mazes=[flat],Unsupported=[]};
                }
                if(dungeon.Mazes.IsEmpty)throw new InvalidDataException($"CN100 raid dungeon {id} has no indexed maze");
                foreach(var maze in dungeon.Mazes)
                {
                    var layout=compiler.Compile(reader,dungeon,maze,preserveExternalWarpOperands:true,requireCountedBoss:false)
                        with{RandomBoss=randomBoss,CoinLimit=coinLimit};
                    if(ozma is not null)
                    {
                        var authored=ozma[id].Route.Mazes.Single(entry=>entry.Ordinal==maze.Ordinal);
                        var entrance=layout.Rooms.Single(room=>room.Cell==layout.Entrance);
                        var boss=layout.Rooms.Single(room=>room.Cell==layout.Boss);
                        if(!authored.MatchesEntrance(entrance.Canonical)||
                           !authored.BossMaps.Contains(boss.Map)||
                           !authored.Hunt.IsEmpty&&authored.MatchLoadedBoss(boss.Canonical) is null)
                            throw new InvalidDataException($"CN100 Ozma dungeon {id} lost its authored entrance or boss targets");
                        if(id is 100000592 or 100000597 or 100000602)
                            layout=layout with{Rooms=layout.Rooms.Select(room=>room with
                                {OzmaPortals=ReadOzmaHubPortals(reader,room.Map,ozma.Keys.ToHashSet())}).ToImmutableArray()};
                        if(id==100000603)layout=layout with{Chariot=ReadOzmaChariot(reader,layout,boss)};
                    }
                    result.Add((id,maze.Ordinal),layout);
                }
            }
            return lateRaidCombatLayouts[channel]=result.ToImmutable();
        }
    }

    private OzmaChariotPassage ReadOzmaChariot(Cn20210930WorldResourceReader reader,NativeRaidLayout layout,NativeRaidRoomSource boss)
    {
        var ride=layout.Rooms.Single(room=>room.Actors.Any(actor=>actor.Template==109012553));
        var map=reader.ReadMap(ride.Map).Document;
        var action=map.Fields.Single(field=>field.Tag=="[basic action]").Values.Single().Reference;
        if(ride.Boss||!NativeRaidRoomSource.Adjacent(ride,boss)||action is null)
            throw new InvalidDataException("Ozma chariot has no route into the authored boss room");
        string path=Path.Join(Path.GetDirectoryName(map.Source.Path),action).Replace('\\','/');
        var tokens=RaidTokens(path);
        int end=-1;
        for(int i=1;i+1<tokens.Length;i++)
            if(tokens[i-1].StringValue=="[DUNGEON SYMBOL SET]"&&tokens[i].StringValue=="Chariot_Level_0"&&
               tokens[i+1] is {Type:0,Value:99}){end=i;break;}
        int timer=end>0?Array.FindLastIndex(tokens,end,token=>token.StringValue=="[CHECK TIME]"):-1;
        if(timer<0||tokens[timer+1] is not {Type:0,Value:>0 and <=180000} duration||
           Enumerable.Range(0,5).Any(i=>end+3*i+1>=tokens.Length||tokens[end+3*i].StringValue!=$"Chariot_Level_{i}"||
               tokens[end+3*i+1] is not {Type:0,Value:99}))
            throw new InvalidDataException("Ozma chariot lacks its timed completion action");
        return new(ride.Map,TimeSpan.FromMilliseconds(duration.Value));
    }

    private static ImmutableArray<int> ReadOzmaHubPortals(Cn20210930WorldResourceReader reader,int map,IReadOnlySet<int> dungeons)
    {
        var ids=reader.ReadMap(map).Document.Fields.Where(field=>field.Tag=="[passive object]")
            .SelectMany(field=>field.Values.Chunk(4)).Where(row=>row.Length==4&&row[0] is {Type:0,Value:>=490013010 and <=490013021})
            .Select(row=>row[0].Value);
        return ids.Select(id=>{
            var fields=reader.ReadPassiveObject(id).Fields;
            if(fields.Single(field=>field.Tag=="[passive object type]").Values is not [{Reference:"[warp object]"}]||
               fields.Single(field=>field.Tag=="[int data]").Values is not
                   [{Value:0},{Value:220},{Type:0,Value:var target},{Value:2},{Value:20000},{Value:0},{Value:-1},{Value:0}]||
               !dungeons.Contains(target))
                throw new InvalidDataException($"Invalid Ozma dungeon portal {id} on map {map}");
            return target;
        }).Distinct().ToImmutableArray();
    }

    internal NativeLateRaidPreparation PrepareLateRaid(byte channel)
    {
        var (camp,delay,phaseSeconds,worldMap,states)=channel switch
        {
            67=>Sirocco(),
            76=>Ozma(),
            _=>throw new ArgumentOutOfRangeException(nameof(channel))
        };
        var open=states.Where(row=>row.State==RaidDungeonState.Open).Select(row=>row.Dungeon).ToImmutableArray();
        var layouts=ReadLateRaidCombatLayouts(channel);
        var initial=open.SelectMany(dungeon=>layouts.Where(row=>row.Key.Dungeon==dungeon).OrderBy(row=>row.Key.Maze)
            .Select(row=>row.Value)).ToImmutableArray();
        if(initial.IsEmpty||!initial.Select(layout=>layout.Dungeon).Distinct().SequenceEqual(open))
            throw new InvalidDataException("Raid preparation lost one of the originally open fortifications");
        var reader=new Cn20210930WorldResourceReader(archive);
        var scene=RaidBattleCamp100.Read(reader,camp,1,worldMap);
        string script=channel==76?OzmaRaidDefinition.Script:"etc/raid/siroco/siroco.etc";
        var tokens=RaidTokens(script);
        var declarations=RaidTokens(script+".symbol");
        var symbols=LateRaidInitialSymbols100.Read(tokens,declarations,channel==76);
        var second=channel==76?LateRaidInitialSymbols100.Read(tokens,declarations,true,phaseIndex:1):[];
        var sirocco=channel==67?SiroccoOpeningGates100.Read(tokens,declarations,initial,reader,RaidTokens):null;
        var next=sirocco is null?[]:sirocco.FloorOneBoard.Where(row=>row.State==RaidDungeonState.Open)
            .Select(row=>layouts[(row.Dungeon,0)]).ToImmutableArray();
        var trials=sirocco is null?[]:sirocco.Trials.Dungeons.Select(dungeon=>layouts[(dungeon,0)]).ToImmutableArray();
        if(sirocco is not null&&(trials.Any(layout=>layout.RandomBoss is not null||
           !layout.Rooms.Any(room=>room.Boss&&room.Actors.Any(actor=>actor.CountsForClear&&!actor.Attached)))||
           sirocco.Trials.Shapes.Any(shape=>!trials.Single(layout=>layout.Dungeon==shape.Main).Rooms
               .Any(room=>room.Boss&&room.Map==shape.BossMap))))
            throw new InvalidDataException("Sirocco trial rules do not resolve to their original boss rooms");
        var siroccoSecond=sirocco is null?null:ReadSiroccoSecond();
        return new(scene,delay,phaseSeconds,states,initial,symbols,second,sirocco,next,trials,siroccoSecond);

        NativeSiroccoSecondPreparation ReadSiroccoSecond()
        {
            var raid=ReadSiroccoStart();
            var phase=raid.OrdinaryPhases[1];
            var openRooms=phase.InitiallyOpen.Select(dungeon=>layouts[(dungeon,0)]).ToImmutableArray();
            var required=raid.OrdinaryPhases[0].RequiredClears;
            if(openRooms.Length!=4||openRooms.Any(room=>room.RandomBoss is null)||
               !required.SequenceEqual(sirocco!.Trials.Shapes.Select(row=>row.Main).Order()))
                throw new InvalidDataException("Sirocco second phase does not match the original trial clears and opening routes");
            var rows=phase.Dungeons.Select(dungeon=>(dungeon,phase.InitialStates[dungeon],phase.SquadLimits[dungeon])).ToImmutableArray();
            var opening=SiroccoSecondOpening100.Read(tokens,declarations,phase,layouts,reader,RaidTokens);
            var nextRooms=opening.NextBoard.Where(row=>row.State==RaidDungeonState.Open).Select(row=>layouts[(row.Dungeon,0)]).ToImmutableArray();
            var finalRooms=opening.Consciousness.FinalBoard.Where(row=>row.State==RaidDungeonState.Open)
                .Select(row=>layouts[(row.Dungeon,0)]).ToImmutableArray();
            if(nextRooms.Any(room=>room.RandomBoss is not null||
                !room.Rooms.Any(map=>map.Boss&&map.Actors.Any(actor=>actor.CountsForClear&&!actor.Attached))))
                throw new InvalidDataException("Sirocco's first second-phase transition did not resolve its authored follow-up dungeons");
            return new(raid.PhaseSeconds[0],raid.PhaseSeconds[1],raid.MovieSeconds,raid.PhaseBreakSeconds,
                required,rows,openRooms,LateRaidInitialSymbols100.Read(tokens,declarations,false,phaseIndex:1),opening,nextRooms,finalRooms);
        }

        (RaidWaitingRoom,int,int,int,ImmutableArray<(int Dungeon,RaidDungeonState State,int Squads)>) Sirocco()
        {
            var raid=ReadSiroccoStart();
            var phase=raid.OrdinaryPhases[0];
            return (raid.Camp,raid.StartDelay,raid.PhaseSeconds[0],raid.WorldMap,
                phase.Dungeons.Select(dungeon=>(dungeon,phase.InitialStates[dungeon],phase.SquadLimits[dungeon])).ToImmutableArray());
        }

        (RaidWaitingRoom,int,int,int,ImmutableArray<(int Dungeon,RaidDungeonState State,int Squads)>) Ozma()
        {
            var raid=ReadOzmaRaid();
            var phase=raid.Phases[0];
            return (raid.Camp,raid.StartDelay,phase.Seconds,raid.WorldMap,
                phase.Dungeons.Select(row=>(row.Id,row.InitialState,row.SquadLimit)).ToImmutableArray());
        }
    }

    internal SiroccoHardCombatPlan100 ReadSiroccoHardCombat()
    {
        const string script="etc/raid/siroco/siroco.etc";
        lock(definitions)
            return siroccoHardCombat??=SiroccoHardCombatPlan100.Read(RaidTokens(script),RaidTokens(script+".symbol"),
                ReadSiroccoStart().HardPhases,ReadLateRaidCombatLayouts(67),new Cn20210930WorldResourceReader(archive),RaidTokens);
    }

    internal NativeLateRaidPreparation PrepareSiroccoHard()
    {
        var raid=ReadSiroccoStart();
        var layouts=ReadLateRaidCombatLayouts(67);
        var hard=ReadSiroccoHardCombat();
        var first=hard.Phases[0].Source;
        var initial=first.Dungeons.Select(dungeon=>(dungeon,first.InitialStates[dungeon],first.SquadLimits[dungeon])).ToImmutableArray();
        var rooms=first.InitiallyOpen.Select(dungeon=>layouts[(dungeon,0)]).ToImmutableArray();
        var symbols=new SiroccoHardBattle100(hard,1).Initialize(DateTimeOffset.UnixEpoch).Symbols.ToImmutableArray();
        var scene=RaidBattleCamp100.Read(new Cn20210930WorldResourceReader(archive),raid.Camp,1,raid.WorldMap);
        return new(scene,raid.StartDelay,raid.PhaseSeconds[0],initial,rooms,symbols);
    }

    internal object CheckPreyRaidWorld()
    {
        var raid=ReadPreyRaid();
        var reader=new Cn20210930WorldResourceReader(archive);
        var town=reader.ReadTown(raid.Camp.Town);
        var areas=town.Areas.Where(area=>area.Id is 1 or 2 or 4 or 5).Select(area=>new{area.Id,area.AreaType}).ToArray();
        if(!areas.Select(area=>area.Id).Order().SequenceEqual(new[]{1,2,4,5}))
            throw new InvalidDataException("CN100 Prey camp or boarding area is missing");
        var routes=raid.Phases.SelectMany(phase=>phase.Dungeons).Select(definition=>{
            var dungeon=reader.ReadDungeon(definition.Id);
            var path=dungeon.Document.Source.Path;
            if(!path.StartsWith("dungeon/gcontents/190307_prey_raid/",StringComparison.Ordinal))
                throw new InvalidDataException($"CN100 Prey dungeon {definition.Id} resolves outside its ordinary raid");
            var maps=dungeon.Mazes.SelectMany(maze=>maze.MapSelections).SelectMany(room=>room.Candidates).Select(row=>row.MapId).Distinct().Order().ToArray();
            if(maps.Length==0)throw new InvalidDataException($"CN100 Prey dungeon {definition.Id} contains no map");
            var sources=maps.Select(id=>new{id,resource=reader.ReadMap(id).Document.Source.Path}).ToArray();
            if(sources.Any(map=>!map.resource.StartsWith("map/gcontents/190307_preyraid/dungeon/",StringComparison.Ordinal)))
                throw new InvalidDataException($"CN100 Prey dungeon {definition.Id} resolves to an unrelated map");
            return new{definition.Id,resource=path,maps=sources};
        }).ToArray();
        return new{areas,routes};
    }

    internal int RaidOpeningGold(int template)=>OzmaBiddingRules.OpeningGold(RaidTokens(Resolve(template).Resource));

    internal int[] ReadGoldCarryLimits()
    {
        var rows=RaidTokens("etc/goldlimitbylevel.etc");
        const string tag="[gold limit from level]";
        int start=Array.FindIndex(rows,row=>row.Type==3&&string.Equals(row.StringValue,tag,StringComparison.OrdinalIgnoreCase));
        if(start<0)throw new InvalidDataException("Native gold carry limit table is missing");
        var limits=new List<int>();
        for(int i=start+1;i<rows.Length&&rows[i].Type!=3;i+=2)
        {
            if(i+1>=rows.Length||rows[i].Type!=0||rows[i].Value!=limits.Count||rows[i+1].Type!=0||rows[i+1].Value<0)
                throw new InvalidDataException("Native gold carry limit table has an invalid row");
            limits.Add(rows[i+1].Value);
        }
        if(limits.Count<=100||limits[100]<=0)throw new InvalidDataException("Native gold carry limits do not reach level 100");
        return limits.ToArray();
    }

    private RaidResourceToken[] RaidTokens(string path)=>archive.ReadScriptTokens(path)
        .Select(token=>new RaidResourceToken(token.ByteOffset,token.Type,token.Value,token.StringValue)).ToArray();

    private (object Native,NativeTradeItemDefinition Definition) DecodeCore(byte[] core,byte[]? variants)
    {
        if(core.Length!=99)throw new InvalidDataException("Native item core is not 99 bytes");
        int item=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(1));var definition=Resolve(item);
        if(core[0]!=definition.Kind)throw new InvalidDataException("Native item kind differs from PVF");
        var native=fromBytes.Invoke(null,[core])!;
        if(variants is {Length:>0})
        {
            if(variants.Length!=5)throw new InvalidDataException("Native custom-ability data is not five bytes");
            customAbilities.SetValue(native,customAbilitiesConstructor.Invoke([variants]));
        }
        return (native,definition);
    }
    public void Dispose()=>archive.Dispose();
}
