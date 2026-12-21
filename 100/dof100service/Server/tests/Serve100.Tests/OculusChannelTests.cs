using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class OculusChannelTests
{
    private const string Town="19 `Synthetic town` 1 `[town]` 11 12 13 14 15 0 100 18 19 20 21 ``";
    private const string Free="501 `Synthetic free` 13 `[pvp]`";
    private const string Ranked="252 `Synthetic ranked` 8 `[pvp]` 1 2 3 4 5 50 90 8 9 10 11 ``";
    private const string Oculus="63 `洞察之眼` 63 `[oculus]` 11 12 13 14 15 100 100 18 19 20 21 ``";
    private static string Script=>"[server]\n0\n"+Town+"\n"+Free+"\n"+Ranked+"\n[/server]\n";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus channel catalog is opt-in and preserves opaque source columns",Catalog);
        yield return("Oculus channel directory and native type63 login have independent complete byte vectors",WireVectors);
        yield return("Oculus selection rejects missing level quest gameplay or prepared lobby without mutation",SelectionRejected);
        yield return("Oculus lobby phases and motion preserve saved character and non-PvP skills",LobbyProtection);
        yield return("Oculus C36 requires the current recruiting party and revalidates native lobby transfers",LobbyTransfers);
        yield return("Oculus town81 walks accept only witnessed temple and hotel points and reselection returns to recruit",LobbyTownWalk);
        yield return("Oculus town81 area and town notifications match the captured route vectors",LobbyTownVectors);
        yield return("Oculus re-selection generation publishes only after a successful selection commit",SelectionGeneration);
    }

    private static Task Catalog()
    {
        var ordinary=LocalChannelCatalog.Parse(Script);Check.Equal(3,ordinary.Entries.Count);
        Check.True(ordinary.Entries.All(row=>row.Id!=63));
        var enabled=LocalChannelCatalog.Parse(Script,includeOculus:true);
        Check.True(enabled.Entries.Select(row=>(row.Id,row.Type)).SequenceEqual(new (ushort,byte)[]{(19,22),(251,13),(252,8),(63,63)}));
        const string expected="[dungeon]\n  `[south_bel_myre]` `贝尔玛尔公国南部`\n[/dungeon]\n[dungeon]\n  `[none]` `自由练习场`\n[/dungeon]\n"
            +"[dungeon]\n  `[oculus]` `洞察之眼`\n[/dungeon]\n[server]\n0\n19 `贝尔玛尔公国南部` 22 `[south_bel_myre]` 11 12 13 14 15 0 100 18 19 20 21 ``\n"
            +"251 `自由练习场` 13 `[none]`\n252 `无双决斗场` 8 `[none]` 1 2 3 4 5 50 100 8 9 10 11 ``\n"+Oculus+"\n[/server]\n";
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Check.Bytes(Encoding.GetEncoding(936).GetBytes(expected),enabled.ChannelScript);
        Check.Bytes(enabled.ChannelScript,LocalChannelCatalog.Parse(expected,includeOculus:true).ChannelScript);
        string source63="63 `Source Oculus label` 63 `[the_oculus]` 91 92 93 94 95 1 99 98 99 100 101 ``";
        string with63=Script.Replace("[/server]",source63+"\n[/server]",StringComparison.Ordinal);
        string sourcePublished=Encoding.GetEncoding(936).GetString(LocalChannelCatalog.Parse(with63,includeOculus:true).ChannelScript);
        Check.True(sourcePublished.Contains("63 `洞察之眼` 63 `[oculus]` 91 92 93 94 95 100 100 98 99 100 101 ``",StringComparison.Ordinal));
        foreach(string invalid in new[]{
            with63.Replace("63 `Source Oculus label` 63","63 `Source Oculus label` 22",StringComparison.Ordinal),
            with63.Replace("[/server]",source63+"\n[/server]",StringComparison.Ordinal),
            Script.Replace("[/server]","63 malformed\n[/server]",StringComparison.Ordinal),
            Script.Replace(Town,"19 `short` 1 `[town]`",StringComparison.Ordinal),
            Script.Replace("15 0 100","15 invalid 100",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalChannelCatalog.Parse(invalid,includeOculus:true));
        string path=Path.Combine(Program.Work,"oculus-channel-"+Guid.NewGuid().ToString("N")+".etc");
        File.WriteAllText(path,Script,new UTF8Encoding(false));
        Check.Bytes(enabled.ChannelScript,LocalChannelCatalog.Read(path,includeOculus:true).ChannelScript);
        return Task.CompletedTask;
    }

    private static Task WireVectors()
    {
        // Synthetic independent complete plaintext: four fixed48-byte rows.
        // 10063 is this server's endpoint choice, not a recovered native port.
        byte[] directory=Convert.FromHexString("010000000000000004000000"+
            "2363682e3139000000000000000000000000000058020000000000003132372e302e302e310000000000000023270000"+
            "2363682e3235310000000000000000000000000058020000000000003132372e302e302e310000000000000005290000"+
            "2363682e3235320000000000000000000000000058020000000000003132372e302e302e31000000000000000c280000"+
            "2363682e3633000000000000000000000000000058020000000000003132372e302e302e31000000000000004F270000");
        Check.Equal(204,directory.Length);
        var catalog=LocalChannelCatalog.Parse(Script,includeOculus:true);
        Check.Bytes(directory,catalog.Directory(id=>id switch {19=>10019,251=>10501,252=>10252,63=>10063,_=>throw new InvalidOperationException()}));
        byte[] login=Convert.FromHexString("0101013F01659F50DE090000003132372E302E302E314F27000000000000000001010000000000000000000000000000000000000000");
        Check.Equal(54,login.Length);Check.Bytes(login,LocalEntryPackets.Login(10063,63));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(0,63));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(65536,63));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(10063,62));
        Check.Throws<ProtocolException>(()=>catalog.Directory(id=>id==63?0:10000+id));
        return Task.CompletedTask;
    }

    private static async Task SelectionRejected()
    {
        var valid=Character();
        var invalid=new[]{valid with {Level=99},valid with {Level=101},
            valid with {Gameplay=valid.Gameplay with {Initialized=false}},
            valid with {Gameplay=valid.Gameplay with {Quests=LocalQuestState.Empty}}};
        foreach(var character in invalid)
        {
            var store=new EntryBoundary(character);
            await using var owner=Owner(store,new SyntheticOculusCatalog());
            await Outcome(owner,new LocalLoginCommand(LocalChannelKind.Oculus),LocalEntryStatus.LoggedIn);
            int writes=store.Saves;
            await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.OculusSelectionUnavailable);
            Check.True(owner.Snapshot.Active);Check.Equal(writes,store.Saves);Check.Equal(0,store.CharacterWrites);
            Check.Equal(LocalEntryPhase.Authenticated,store.Current.Phase);Check.True(store.Current.Selected is null);
            Check.Equal(0L,owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        }
        foreach(ILocalOculusCatalog? catalog in new ILocalOculusCatalog?[]{null,new SyntheticOculusCatalog(missing:true),
            new SyntheticOculusCatalog(recruit:new(82,1,990,328)),new SyntheticOculusCatalog(recruit:new(81,2,990,328))})
        {
            var store=new EntryBoundary(valid);await using var owner=Owner(store,catalog);
            await Outcome(owner,new LocalLoginCommand(LocalChannelKind.Oculus),LocalEntryStatus.LoggedIn);
            await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.OculusSelectionUnavailable);
            Check.Equal(0,store.Saves);Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected is null);
        }
    }

    private static async Task LobbyProtection()
    {
        var original=Character();var store=new EntryBoundary(original);var routes=new Routes();var catalog=new SyntheticOculusCatalog();
        await using var owner=Owner(store,catalog,routes);
        await Outcome(owner,new LocalLoginCommand(LocalChannelKind.Oculus),LocalEntryStatus.LoggedIn);
        await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
        Check.True(ReferenceEquals(original,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected));
        Check.Equal(0,routes.HomeReads);Check.True(!LocalSkillBuilds.IsDuel(owner.Snapshot.Get<LocalChannelState>()));
        await Outcome(owner,new LocalPositionCommand(1000,300,5),LocalEntryStatus.InvalidPhase);
        await Outcome(owner,new LocalTownSyncCommand(BootstrapOnly:true),LocalEntryStatus.OculusLoading);
        Check.Equal(LocalEntryPhase.TownLoading,store.Current.Phase);
        Check.Equal(new LocalTownPoint(81,1,990,328,5),owner.Snapshot.Get<LocalChannelState>()!.Position);
        int loadingWrites=store.Saves;
        await Outcome(owner,new LocalTownSyncCommand(BootstrapOnly:true),LocalEntryStatus.TownSyncIgnored);
        Check.Equal(loadingWrites,store.Saves);
        await Outcome(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusReady);
        Check.Equal(LocalEntryPhase.TownReady,store.Current.Phase);Check.True(owner.Snapshot.Get<LocalChannelState>()!.Ready);
        int readyWrites=store.Saves;
        await Outcome(owner,new LocalTownSyncCommand(),LocalEntryStatus.AlreadyTownReady);
        await Outcome(owner,new LocalPositionCommand(1100,400,9,333),LocalEntryStatus.OculusMovementObserved);
        await Outcome(owner,new LocalMotionCommand(1101,401,7,444,6,123),LocalEntryStatus.OculusMovementObserved);
        Check.Equal(new LocalTownPoint(81,1,1101,401,5),owner.Snapshot.Get<LocalChannelState>()!.Position);
        await Outcome(owner,new LocalPositionCommand(1201,400,5),LocalEntryStatus.Invalid);
        await Outcome(owner,new LocalPositionCommand(1100,400,0),LocalEntryStatus.Invalid);
        await Outcome(owner,new LocalMotionCommand(1100,400,5,444,0,1),LocalEntryStatus.Invalid);
        await Outcome(owner,new LocalRoomReturnCommand(),LocalEntryStatus.InvalidPhase);
        var changed=(LocalEntryOutcome)(await owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1))).Outcome!;
        Check.True(changed.Status is LocalEntryStatus.InvalidPhase or LocalEntryStatus.Invalid);
        Check.Equal(readyWrites,store.Saves);Check.Equal(0,store.CharacterWrites);
        Check.True(ReferenceEquals(original,store.Current.Selected));
        Check.True(ReferenceEquals(original,store.Current.Characters[0]));
        Check.True(ReferenceEquals(original.Gameplay,store.Current.Selected!.Gameplay));
        Check.Equal((ushort)11,store.Current.Selected.Gameplay.Skills[0].Id);
        Check.Equal((ushort)22,store.Current.Selected.Gameplay.DuelSkills!.Skills[0].Id);
        store.LeaseLost=true;
        await Outcome(owner,new LocalPositionCommand(1102,402,5),LocalEntryStatus.LeaseLost);
        Check.Equal(new LocalTownPoint(81,1,1101,401,5),owner.Snapshot.Get<LocalChannelState>()!.Position);
        Check.Equal(readyWrites,store.Saves);
    }

    private static async Task SelectionGeneration()
    {
        var store=new EntryBoundary(Character());await using var owner=Owner(store,new SyntheticOculusCatalog());
        await Outcome(owner,new LocalLoginCommand(LocalChannelKind.Oculus),LocalEntryStatus.LoggedIn);
        await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
        Check.Equal(1L,owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        await Outcome(owner,new LocalReturnCommand(),LocalEntryStatus.Returned);
        Check.True(owner.Snapshot.Get<LocalChannelState>()!.Position is null);
        Check.Equal(1L,owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        store.FailNextCommit=true;
        await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.PersistenceFailure);
        Check.True(store.Current.Selected is null);Check.Equal(1L,owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
        Check.Equal(2L,owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.InvalidPhase);
        Check.Equal(2L,owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);Check.Equal(0,store.CharacterWrites);
        // Existing town/duel selections do not advance the Oculus generation.
        foreach(var kind in new[]{LocalChannelKind.Town,LocalChannelKind.FreeDuel,LocalChannelKind.RankedDuel})
        {
            var ordinary=new EntryBoundary(Character());await using var other=Owner(ordinary,new SyntheticOculusCatalog());
            await Outcome(other,new LocalLoginCommand(kind),LocalEntryStatus.LoggedIn);
            await Outcome(other,new LocalSelectCommand(0),LocalEntryStatus.Selected);
            Check.Equal(0L,other.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        }
    }

    private static async Task LobbyTransfers()
    {
        var original=Character();var store=new EntryBoundary(original);
        await using var owner=Owner(store,new SyntheticOculusCatalog(),new Routes());
        await Outcome(owner,new LocalLoginCommand(LocalChannelKind.Oculus),LocalEntryStatus.LoggedIn);
        await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
        await Outcome(owner,new LocalTownSyncCommand(BootstrapOnly:true),LocalEntryStatus.OculusLoading);
        await Outcome(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusReady);
        int writes=store.Saves;
        var wait=new LocalTownChangeCommand(81,2,700,260,5,81,1);
        var recruit=new LocalTownChangeCommand(81,1,990,328,5,81,2);
        await Outcome(owner,wait,LocalEntryStatus.InvalidPhase);
        await Outcome(owner,new LocalTownChangeCommand(81,1,990,328,5,81,1),LocalEntryStatus.OculusAreaChanged);
        await Outcome(owner,new LocalTownChangeCommand(81,1,990,328,0,81,1),LocalEntryStatus.OculusAreaChanged);
        Check.Equal((byte)0,owner.Snapshot.Get<LocalChannelState>()!.Position!.Direction);
        await owner.SubmitAsync(new SeedPartyCommand(LocalOculusPhase.Recruiting));
        await Outcome(owner,wait,LocalEntryStatus.OculusAreaChanged);
        var trace=owner.Snapshot.Get<LocalChannelState>()!.LastTransition;
        Check.Equal(new LocalTownPoint(81,2,700,260,5),owner.Snapshot.Get<LocalChannelState>()!.Position);
        await Outcome(owner,wait,LocalEntryStatus.OculusAreaChanged);
        Check.True(ReferenceEquals(trace,owner.Snapshot.Get<LocalChannelState>()!.LastTransition));
        foreach(var wrong in new[]{recruit with {PreviousTown=80},recruit with {PreviousArea=3},
            recruit with {Town=82},recruit with {X=991},recruit with {Direction=8},
            recruit with {TransitionKind=5},recruit with {TargetNpcId=1},recruit with {NativeNpc=true}})
            await Outcome(owner,wrong,LocalEntryStatus.Invalid);
        foreach(var phase in new[]{LocalOculusPhase.Starting,LocalOculusPhase.Running,LocalOculusPhase.Cleared})
        {
            await owner.SubmitAsync(new SeedPartyCommand(phase));
            await Outcome(owner,recruit,LocalEntryStatus.InvalidPhase);
        }
        await owner.SubmitAsync(new SeedPartyCommand(LocalOculusPhase.Failed));
        await Outcome(owner,recruit,LocalEntryStatus.OculusAreaChanged);
        await Outcome(owner,recruit,LocalEntryStatus.OculusAreaChanged);
        await Outcome(owner,wait,LocalEntryStatus.InvalidPhase);
        await owner.SubmitAsync(new SeedPartyCommand(LocalOculusPhase.Recruiting));
        await Outcome(owner,wait,LocalEntryStatus.OculusAreaChanged);
        await owner.SubmitAsync(new SeedPartyCommand(LocalOculusPhase.Recruiting,GenerationDelta:-1));
        await Outcome(owner,recruit,LocalEntryStatus.InvalidPhase);
        await Outcome(owner,new LocalPositionCommand(701,261,5),LocalEntryStatus.InvalidPhase);
        Check.Equal(new LocalTownPoint(81,2,700,260,5),owner.Snapshot.Get<LocalChannelState>()!.Position);
        await owner.SubmitAsync(new SeedPartyCommand(LocalOculusPhase.Recruiting));
        await Outcome(owner,recruit,LocalEntryStatus.OculusAreaChanged);
        await Outcome(owner,recruit,LocalEntryStatus.OculusAreaChanged);
        Check.Equal(writes,store.Saves);Check.Equal(0,store.CharacterWrites);
        Check.True(ReferenceEquals(original,store.Current.Selected));
        // The old state remains a stale session value after returning to the
        // same character. Generation fencing must prevent its re-use.
        await Outcome(owner,new LocalReturnCommand(),LocalEntryStatus.Returned);
        await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
        await Outcome(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusLoading);
        await Outcome(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusReady);
        Check.Equal(2L,owner.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        await Outcome(owner,wait,LocalEntryStatus.InvalidPhase);
        await owner.SubmitAsync(new SeedPartyCommand(LocalOculusPhase.Recruiting,Mode:3));
        await Outcome(owner,wait,LocalEntryStatus.TownRouteUnavailable);
        await owner.SubmitAsync(new SeedPartyCommand(LocalOculusPhase.Recruiting));
        await Outcome(owner,wait with {Direction=0},LocalEntryStatus.OculusAreaChanged);
        Check.Equal((byte)0,owner.Snapshot.Get<LocalChannelState>()!.Position!.Direction);
        await Outcome(owner,recruit with {Direction=6},LocalEntryStatus.OculusAreaChanged);
        Check.Equal((byte)6,owner.Snapshot.Get<LocalChannelState>()!.Position!.Direction);
        Check.Equal(0,store.CharacterWrites);
    }

    private static async Task LobbyTownWalk()
    {
        var original=Character();var store=new EntryBoundary(original);var routes=new Routes();
        await using var owner=Owner(store,new SyntheticOculusCatalog(),routes);
        await Outcome(owner,new LocalLoginCommand(LocalChannelKind.Oculus),LocalEntryStatus.LoggedIn);
        await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
        await Outcome(owner,new LocalTownSyncCommand(BootstrapOnly:true),LocalEntryStatus.OculusLoading);
        await Outcome(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusReady);
        var recruit=new LocalTownPoint(81,1,990,328,5);
        var temple=new LocalTownPoint(81,3,822,193,5);
        var templeReturn=new LocalTownPoint(81,1,90,321,5);
        var hotel=new LocalTownPoint(81,0,445,377,5);
        int writes=store.Saves;
        Check.Equal(recruit,owner.Snapshot.Get<LocalChannelState>()!.Position);
        bool SavesUnchanged()=>store.Saves==writes;
        async Task Change(LocalTownPoint expected,LocalEntryStatus status,LocalTownChangeCommand command)
        {
            await Outcome(owner,command,status);
            Check.Equal(expected,owner.Snapshot.Get<LocalChannelState>()!.Position);
        }
        // 招募厅→下方圣殿 area3→返回招募厅；同一对字节可重放且不替换已记录来源。
        var intoTemple=new LocalTownChangeCommand(81,3,822,193,5,81,1);
        await Change(temple,LocalEntryStatus.OculusAreaChanged,intoTemple);
        var firstTrace=owner.Snapshot.Get<LocalChannelState>()!.LastTransition;
        Check.Equal(recruit,firstTrace!.From);Check.Equal(temple,firstTrace.To);
        await Change(temple,LocalEntryStatus.OculusAreaChanged,intoTemple);
        Check.True(ReferenceEquals(firstTrace,owner.Snapshot.Get<LocalChannelState>()!.LastTransition));
        foreach(var wrong in new[]{
            intoTemple with {X=823},intoTemple with {Y=192},intoTemple with {PreviousArea=2},
            new LocalTownChangeCommand(81,4,395,265,5,81,3),
            new LocalTownChangeCommand(81,1,990,328,5,81,3),
            new LocalTownChangeCommand(81,3,822,193,5,81,3)})
            await Outcome(owner,wrong,LocalEntryStatus.Invalid);
        Check.Equal(temple,owner.Snapshot.Get<LocalChannelState>()!.Position);Check.True(SavesUnchanged());
        var back=new LocalTownChangeCommand(81,1,90,321,5,81,3);
        await Change(templeReturn,LocalEntryStatus.OculusAreaChanged,back);
        var returnTrace=owner.Snapshot.Get<LocalChannelState>()!.LastTransition;
        await Change(templeReturn,LocalEntryStatus.OculusAreaChanged,back);
        Check.True(ReferenceEquals(returnTrace,owner.Snapshot.Get<LocalChannelState>()!.LastTransition));
        // 招募厅→上方赛丽亚旅馆 area0；旅馆普通出口由客户端拦截，只允许重选角色回招募厅。
        var toHotel=new LocalTownChangeCommand(81,0,445,377,5,81,1);
        await Change(hotel,LocalEntryStatus.OculusAreaChanged,toHotel);
        var hotelTrace=owner.Snapshot.Get<LocalChannelState>()!.LastTransition;
        await Change(hotel,LocalEntryStatus.OculusAreaChanged,toHotel);
        Check.True(ReferenceEquals(hotelTrace,owner.Snapshot.Get<LocalChannelState>()!.LastTransition));
        foreach(var door in new[]{
            new LocalTownChangeCommand(81,1,90,321,5,81,0),
            new LocalTownChangeCommand(81,1,990,328,5,81,0),
            new LocalTownChangeCommand(81,3,822,193,5,81,0),
            new LocalTownChangeCommand(81,0,445,377,5,81,0)})
            await Outcome(owner,door,LocalEntryStatus.Invalid);
        Check.Equal(hotel,owner.Snapshot.Get<LocalChannelState>()!.Position);
        Check.True(SavesUnchanged());Check.Equal(0,store.CharacterWrites);
        Check.True(ReferenceEquals(original,store.Current.Selected));
        // 从旅馆/圣殿重选角色后，两个同步阶段重新把频道站位投影到 81/1 990,328，不复用旧区域。
        foreach(var point in new[]{hotel,temple})
        {
            if(point==temple)
            {
                await Outcome(owner,new LocalReturnCommand(),LocalEntryStatus.Returned);
                await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
                await Outcome(owner,new LocalTownSyncCommand(BootstrapOnly:true),LocalEntryStatus.OculusLoading);
                await Outcome(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusReady);
                await Change(temple,LocalEntryStatus.OculusAreaChanged,intoTemple);
            }
            Check.Equal(point,owner.Snapshot.Get<LocalChannelState>()!.Position);
            await Outcome(owner,new LocalReturnCommand(),LocalEntryStatus.Returned);
            Check.True(owner.Snapshot.Get<LocalChannelState>()!.Position is null);
            await Outcome(owner,new LocalSelectCommand(0),LocalEntryStatus.Selected);
            await Outcome(owner,new LocalTownSyncCommand(BootstrapOnly:true),LocalEntryStatus.OculusLoading);
            Check.Equal(recruit,owner.Snapshot.Get<LocalChannelState>()!.Position);
            await Outcome(owner,new LocalTownSyncCommand(),LocalEntryStatus.OculusReady);
            Check.Equal(recruit,owner.Snapshot.Get<LocalChannelState>()!.Position);
            Check.Equal(0,store.CharacterWrites);
            Check.True(ReferenceEquals(original,store.Current.Selected));
        }
    }

    private static Task LobbyTownVectors()
    {
        var character=new LocalCharacterView(1,"OCULUS",0,100,0,1,new byte[92],true,
            81,1,990,328,5,1);
        foreach(var (area,x,y,login,areaHex,townHex) in new[]{
            ((byte)3,(ushort)822,(ushort)193,false,"010051000000033603C1000501000000","5100000003010001003603C100050101"),
            ((byte)1,(ushort)90,(ushort)321,false,"010051000000015A0041010501000000","5100000001010001005A004101050101"),
            ((byte)0,(ushort)445,(ushort)377,false,"01005100000000BD0179010501000000","510000000001000100BD017901050101"),
            ((byte)1,(ushort)990,(ushort)328,true,"01005100000001DE0348010001000000","510000000101000100DE034801000101")})
        {
            var view=character with {Area=area,X=x,Y=y};
            byte[] areaBody=Convert.FromHexString(areaHex),townBody=Convert.FromHexString(townHex);
            Check.True(areaBody[13..].All(b=>b==0));
            bool previous=Serve100.Protocol.Native.NativeGameCodec.Enabled;
            try
            {
                Serve100.Protocol.Native.NativeGameCodec.Enabled=true;
                Check.Bytes(areaBody[..13],LocalEntryPackets.Area(view,login));
                Check.Bytes(townBody,LocalEntryPackets.Town(view,login));
            }
            finally{Serve100.Protocol.Native.NativeGameCodec.Enabled=previous;}
        }
        // 捕获的 21 字节业务字段（线上块填充的尾零不属于业务正文）。
        foreach(var (body,town,area,x,y,direction,previousTown,previousArea) in new[]{
            ("51000000033603C100055100000001000000000000000000",81u,(byte)3,(ushort)822,(ushort)193,(byte)5,81u,(byte)1),
            ("51000000015A004101055100000003000000000000000000",81u,(byte)1,(ushort)90,(ushort)321,(byte)5,81u,(byte)3),
            ("5100000000BD017901055100000001000000000000000000",81u,(byte)0,(ushort)445,(ushort)377,(byte)5,81u,(byte)1)})
        {
            var request=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(body)[..21]);
            Check.Equal(town,request.Town);Check.Equal(area,request.Area);Check.Equal(x,request.X);Check.Equal(y,request.Y);
            Check.Equal(direction,request.Direction);Check.Equal(previousTown,request.PreviousTown);
            Check.Equal(previousArea,request.PreviousArea);Check.True(request.OpaqueTail.All(b=>b==0));
        }
        return Task.CompletedTask;
    }

    private static GameSession Owner(EntryBoundary store,ILocalOculusCatalog? catalog,Routes? routes=null)
        =>new(8,new SeedPartyExecutor(new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),routes,oculus:catalog)));

    private static async Task Outcome(GameSession owner,SessionCommand command,LocalEntryStatus expected)
        =>Check.Equal(expected,((LocalEntryOutcome)(await owner.SubmitAsync(command)).Outcome!).Status);

    private static LocalCharacter Character()
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        return new(7,0,"OCULUS",0,100,1,12,template.Stats,8,2,345,456,3,0,template.SourceHash,
            RoomReturnPoint:new(2,1,123,234,7))
        {Gameplay=new([new(11,1,0)],LocalProgressionState.Empty with {Sp=321,Tp=12},
            LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12167,1)},true)
            {DuelSkills=new([new(22,1,0)],123,4)}};
    }

    private sealed class Routes:ILocalTownRoutes
    {
        public int HomeReads {get;private set;}
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)
            =>town==81&&area is >=0 and <=3&&level==100&&x<=1200&&y<=600;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public LocalTownPoint? RoomEntry(ushort town,byte level)
        {HomeReads++;return new(38,1,111,222,5);}
    }

    // Test-only state fixture; production party creation is covered by the
    // Oculus owner tests. This isolates entry's handling of the current party.
    private sealed record SeedPartyCommand(LocalOculusPhase Phase,ushort Mode=2,long GenerationDelta=0):SessionCommand;
    private sealed record SeedPartyOutcome(LocalOculusState State):IModuleOutcome
    {
        public string Status=>"SyntheticOculusParty";
        public ImmutableArray<IModuleState> StateChanges=>[State];
    }
    private sealed class SeedPartyExecutor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not SeedPartyCommand seed)return inner.ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var channel=context.Snapshot.Get<LocalChannelState>()!;
            var party=new LocalOculusState(account.OwnerGuid,account.Epoch,account.Selected!.Id,
                channel.SelectionGeneration+seed.GenerationDelta,Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),
                1,seed.Mode,seed.Phase,0,[],0,new('A',64)){Members=[account.Selected.Id]};
            return ValueTask.FromResult(new CommandEffect("SyntheticOculusParty",new SeedPartyOutcome(party)));
        }
    }

    private sealed class EntryBoundary(LocalCharacter character):ILocalEntryStore
    {
        public LocalAccountSnapshot Current {get;private set;}=new("local",Guid.Empty,0,LocalEntryPhase.Exited,[character],null);
        public int Saves {get;private set;}
        public int CharacterWrites {get;private set;}
        public bool FailNextCommit {get;set;}
        public bool LeaseLost {get;set;}
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {
            if(LeaseLost||Current.OwnerGuid!=owner||Current.Epoch!=epoch)throw new LocalEntryLeaseException();
            return Task.FromResult(Current);
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)
            =>ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,Current with {OwnerGuid=owner,Epoch=Current.Epoch+1,
                Phase=LocalEntryPhase.Authenticated,Selected=null}));
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,
            LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
            bool releaseOwner,CancellationToken token)
        {
            if(expected.OwnerGuid!=Current.OwnerGuid||expected.Epoch!=Current.Epoch||expected.Phase!=Current.Phase)
                throw new LocalEntryLeaseException();
            Saves++;return ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,next));
        }
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        private sealed class Write(EntryBoundary store,LocalAccountSnapshot proposed):IPreparedLocalEntryWrite
        {
            public LocalAccountSnapshot Proposed=>proposed;
            public void Commit()
            {
                if(store.FailNextCommit)
                {store.FailNextCommit=false;throw new LocalEntryPersistenceException("Commit",new InvalidOperationException("Synthetic rejected commit"));}
                if(!store.Current.Characters.SequenceEqual(proposed.Characters))store.CharacterWrites++;
                store.Current=proposed;
            }
            public void Dispose(){}
        }
    }

    private sealed class SyntheticOculusCatalog:ILocalOculusCatalog
    {
        public ImmutableArray<LocalOculusModeDefinition> Modes {get;}
        public LocalOculusModeDefinition? Get(ushort mode)=>Modes.FirstOrDefault(row=>row.Mode==mode);
        public SyntheticOculusCatalog(bool missing=false,LocalOculusAreaPosition? recruit=null)
        {
            var rules=new LocalOculusModeRules
            {
                PlayTimeSeconds=1200,NeedFatigue=30,DailyEntryLimit=1,WeeklyEntryLimit=2,WeeklyBossRewardLimit=1,
                MinimumMembers=1,RecruitingArea=recruit??new(81,1,990,328),WaitingArea=new(81,2,700,260),
                ShopNpcId=900,ShopOpenMonsterId=70,BossMonsterId=50,LuiseMonsterId=51,RoseberyRonMonsterId=52,
                NayuPassiveObjectId=91,QuestClearCondition=1
            };
            var shared=new LocalOculusSharedRules
            {
                DisconnectWaitTime=1,DisconnectRetryItemId=2,MovieTime=3,EnterTime=4,
                EffectPassiveObjectId=5,RepairMachineIndex=6,SourceHash=new('B',64)
            };
            var mode=new LocalOculusModeDefinition(0,new(100000007,100,0,0,0,new(0,0,100,[])),rules,shared)
            {
                ClearMapId=100,ClearMapRawValue=1,SpawnPlanKind="synthetic",SourceDungeonEntryFatigue=8,
                SourceCoinLimit=2,SourceHash=new('A',64)
            };
            Modes=missing?[]:[mode,mode with {Mode=2},mode with {Mode=6}];
        }
    }
}
