using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task ActualOzmaGuide()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var templates=new LocalPvfItemTemplates(resources);
        var catalog=new LocalDungeonCatalog(resources,itemTemplates:templates);
        var dungeon=catalog.OzmaGuideEntrance??throw new InvalidDataException("Missing Ozma guide entrance");
        Check.True(dungeon is {Id:400001551,MinimumLevel:100,Difficulty:0,BossX:4,BossY:0,
            EntryFatigueCost:0,RoomFatigueCost:0,DisableExperience:true,ExperienceMultiplier:0,
            DisableDrops:true,DisableClearReward:true,UsesOrdinaryRewards:false});
        var quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12422,1)};
        var character=new LocalCharacter(735,0,"GUIDE",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=quests}};
        var account=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var channel=new LocalChannelState(LocalChannelKind.Ozma,true,new(98,2,500,250,5));
        var options=new LocalRaidOptions(7,"GUIDE",1,0,0,7);
        var raid=new LocalRaidState((78u<<16)|3,options);
        var guide=new LocalOzmaGuide(catalog,new([account.Account]));
        Check.True(guide.Ready(account,channel,raid));
        Check.True(!catalog.AvailableForCharacter(196,character).Contains(dungeon.Id));
        Check.True(catalog.GetForCharacter(196,dungeon.Id,character,0,[]) is null);
        Check.True(!new LocalOzmaGuide(catalog,new([])).Ready(account,channel,raid));
        Check.True(!new LocalOzmaGuide(catalog,new(["*"])).Ready(account with {Account="other"},channel,raid));
        Check.True(!guide.Ready(account with {Phase=LocalEntryPhase.TownLoading},channel,raid));
        Check.True(!guide.Ready(account with {Selected=character with {Level=99}},channel,raid));
        Check.True(guide.Ready(account with {Selected=character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}}},channel,raid));
        Check.True(!guide.Ready(account with {Selected=character with {Gameplay=character.Gameplay with {Initialized=false}}},channel,raid));
        Check.True(!guide.Ready(account,channel with {Kind=LocalChannelKind.Siroco},raid));
        Check.True(!guide.Ready(account,channel with {Position=new(98,1,500,250,5)},raid));
        Check.True(!guide.Ready(account,channel with {Ready=false},raid));
        Check.True(!guide.Ready(account,channel,LocalRaidState.Empty));
        foreach(uint key in new uint[]{(76u<<16)|3,78u<<16,(78u<<16)|65535})
            Check.True(!guide.Ready(account,channel,raid with {Key=key}));
        foreach(var bad in new[]{options with {Raid=6},options with {Option0=0},options with {Option1=1},
            options with {Option2=1},options with {Filter=0}})
            Check.True(!guide.Ready(account,channel,raid with {Options=bad}));

        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            OzmaGuideMaps(resources,catalog,templates,character);
            Room(dungeon.Start,0,400004342,[]);
            Room(dungeon.Rooms.Single(r=>r.X==1&&r.Y==0),1,400004343,
                [109013005,109013005,107002248,109013005,109013005,107002248]);
        }
        finally{NativeGameCodec.Enabled=previous;}
        await LocalEntryTests.RunOzmaGuideTcp(catalog,true);

        void Room(LocalDungeonRoom room,byte x,uint map,uint[] ids)
        {
            Check.Equal(x,room.X);Check.Equal((byte)0,room.Y);Check.Equal(map,room.MapId);
            Check.True(room.Companions.IsEmpty&&room.Monsters.Select(m=>m.Code).SequenceEqual(ids));
            Check.True(room.Monsters.All(m=>m is {Level:135,Type:0,HellPhase:0,AiScriptIndex:null,NativeSpawnIndex:null}));
            const uint seed=0x12345678;
            var run=new LocalDungeonWireRun(dungeon.Id,dungeon.MazeIndex,dungeon.BossX,dungeon.BossY,x,0,room.MapId,seed,
                room.Monsters.Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type)).ToArray());
            // Native N29 uses a 19-byte header, 22 bytes per ordinary monster and a four-byte trailer.
            var packet=LocalDungeonPackets.Start(run);
            Check.Equal(23+22*ids.Length,packet.Length);
            var reader=new PacketReader(packet);
            Check.Equal(x,reader.U8());Check.Equal((ushort)0,reader.U16());Check.Equal(seed,reader.U32());
            Check.Equal((ushort)2,reader.U16());Check.Equal(1u,reader.U32());Check.Equal((byte)1,reader.U8());
            Check.Equal(map,reader.U32());Check.Equal((byte)ids.Length,reader.U8());
            for(int i=0;i<ids.Length;i++)
            {
                Check.Equal((ushort)0,reader.U16());Check.Equal((uint)i,reader.U32());Check.Equal((ushort)(402+i),reader.U16());
                Check.Equal(ids[i],reader.U32());Check.Equal(135u,reader.U32());Check.Equal((byte)255,reader.U8());
                Check.Equal(100u,reader.U32());Check.Equal((byte)0,reader.U8());
            }
            Check.Equal(0xFF000000u,reader.U32());reader.End();
        }
    }
}
