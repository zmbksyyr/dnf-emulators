using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static ImmutableHashSet<uint> PvfDifficultyAllowList(LocalDungeonDefinition definition)
    {
        int slot;
        if(definition.ChallengeStages.IsEmpty)slot=definition.Difficulty;
        else
        {
            var enabled=definition.DifficultyDropItems.Select((items,index)=>(items,index))
                .Where(row=>!row.items.IsEmpty).Select(row=>row.index).ToArray();
            int stage=Array.IndexOf(definition.ChallengeStages.ToArray(),definition.ChallengeStage);
            if(stage<0||stage>=enabled.Length)return ImmutableHashSet<uint>.Empty;
            slot=enabled[stage];
        }
        return slot<0||slot>=definition.DifficultyDropItems.Length
            ?ImmutableHashSet<uint>.Empty:definition.DifficultyDropItems[slot].ToImmutableHashSet();
    }

    private static Task FarmingChallengeAdmission()
    {
        foreach(uint id in LocalFarmingDungeonRules.ChallengeIds)
        {
            int gate=LocalFarmingDungeonRules.Gate(id);
            ushort quest=gate==183?(ushort)12121:(ushort)12143;
            bool locked=id is 100000199 or 100000209 or 100000210 or 100000211;
            string world=$"[dungeon]\n{id} [is clear quest] {quest}\n[/dungeon]\n"
                +(locked?$"[lock dungeon]\n{id} 12185\n[/lock dungeon]\n":"");
            string dungeon=GhentDungeon.Replace("\n96\n","\n100\n",StringComparison.Ordinal)
                +"[challenge dungeon]\n[limit party count]\n1\n[select dungeon normal disable]\n1\n[enter limit anti evil]\n"
                +"[flexible difficulty table]\n[difficulty]\n4\n[monsterapc diff table list]\n`one.tbl` `two.tbl` `` `` ``\n[/monsterapc diff table list]\n[/flexible difficulty table]\n";
            // The ordinary guide has no challenge rows. A guessed guide alias
            // would block these entries or grant another dungeon's daily card.
            var catalog=LocalDungeonCatalog.ParseFarmingResources(world,"",dungeon,_=>Room,_=>true,id,gate);
            var character=GhentCharacter() with
            {
                Stats=GhentCharacter().Stats with
                {
                    Values=GhentCharacter().Stats.Values.SetItem("fame",10000)
                }
            };
            character=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
                {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(quest,1).Add(12185,1)}}};
            Check.True(catalog.AvailableForCharacter(gate,character).SequenceEqual(new[]{id}));
            Check.True(catalog.AvailableForCharacter(gate==183?184:183,character).IsEmpty);
            foreach(ushort stage in new ushort[]{1,2})
            foreach(uint seed in new uint[]{0,1,2,3})
            {
                var definition=catalog.GetForCharacter(gate,id,character,0,[],4,seed,stage)!;
                Check.Equal(id,definition.Id);Check.Equal((byte)4,definition.Difficulty);Check.Equal(stage,definition.ChallengeStage);
                Check.Equal((byte)(seed%2),definition.MazeIndex);
                Check.Equal((ushort)8,definition.EntryFatigueCost);Check.Equal((ushort)0,definition.RoomFatigueCost);
                Check.True(catalog.PreparedDefinitions().Any(row=>row.MatchesPreparedVariant(definition)));
                byte[] info=LocalDungeonPackets.Info(new(id,definition.MazeIndex,definition.BossX,definition.BossY,
                    definition.Start.X,definition.Start.Y,definition.Start.MapId,seed,[]){Difficulty=4,ChallengeStage=stage});
                Check.Equal((byte)4,info[4]);Check.Equal(stage,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(5)));
                // Native04F86B20 uses selected index+1 in C16 U16 at5.
                byte[] body=new byte[21];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,id);
                body[4]=4;body[5]=(byte)stage;body[9]=255;body[10]=255;
                Check.True(LocalDungeonPackets.SupportedOptions(RequestParser.Enter(body)));
                // Actual native challenge entry carries Field7=6; it must
                // remain accepted while ordinary mode keeps the zero marker.
                body[7]=6;
                Check.True(LocalDungeonPackets.SupportedOptions(RequestParser.Enter(body)));
                body[7]=0;
            }
            foreach(byte difficulty in new byte[]{0,1,2,3,255})
                Check.True(catalog.GetForCharacter(gate,id,character,0,[],difficulty,0,1) is null);
            foreach(ushort stage in new ushort[]{0,3,5,ushort.MaxValue})
                Check.True(catalog.GetForCharacter(gate,id,character,0,[],4,0,stage) is null);
            var below=character with {Stats=character.Stats with {Values=character.Stats.Values.SetItem("fame",9884)}};
            Check.True(catalog.AvailableForCharacter(gate,below).Contains(id));
            // Keep the qualified resource visible to Game admission so its
            // low-fame rejection reaches the native notice path. The catalog
            // must not swallow that reason by returning an unknown dungeon.
            Check.True(catalog.GetForCharacter(gate,id,below,0,[],4,0,1) is not null);
            Check.True(!LocalFarmingDungeonRules.ChallengeFameEligible(below));
            var at=character with {Stats=character.Stats with {Values=character.Stats.Values.SetItem("fame",9885)}};
            Check.True(catalog.GetForCharacter(gate,id,at,0,[],4,0,1) is not null);
            Check.True(catalog.GetForCharacter(gate,id,character with {Level=99},0,[],4,0,1) is null);
            Check.True(catalog.AvailableForCharacter(gate,character with {Gameplay=character.Gameplay with
                {Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.Remove(quest)}}}).IsEmpty);
            if(locked)Check.True(catalog.GetForCharacter(gate,id,character with {Gameplay=character.Gameplay with
                {Quests=character.Gameplay.Quests with {Cleared=character.Gameplay.Quests.Cleared.Remove(12185)}}},0,[],4,0,1) is null);
            Check.True(!LocalDungeonSpecialRewardRules.Supported(id));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseFarmingResources(world,"",
                dungeon.Replace("[challenge dungeon]","[unsupported]",StringComparison.Ordinal),_=>Room,_=>true,id,gate));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseFarmingResources(world,"",
                dungeon.Replace("[limit party count]\n1","[limit party count]\n4",StringComparison.Ordinal),_=>Room,_=>true,id,gate));
        }
        return Task.CompletedTask;
    }
    private static void FarmingChallengeActual(PvfResourceProvider resources,LocalPvfItemTemplates items,
        LocalDungeonCatalog catalog,LocalDungeonDropCatalog drops,LocalDungeonPaidCardRewardCatalog paid)
    {
        var materials=new LocalAwakeningMaterialDropCatalog(resources,items);materials.Prepare(catalog.PreparedDefinitions());
        AwakeningMaterialResourceTests.ActualWorldSources(items,materials);
        var pvfRewards=LocalDungeonPvFRewardCatalog.Prepare(resources,items,catalog.PreparedDefinitions());
        var character=GhentCharacter() with
        {
            Stats=GhentCharacter().Stats with
            {
                Values=GhentCharacter().Stats.Values.SetItem("fame",10000)
            }
        };
        character=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12121,1).Add(12143,1).Add(12185,1)}}};
        var evidence=new List<object>();
        foreach(uint id in LocalFarmingDungeonRules.ChallengeIds)
        {
            int gate=LocalFarmingDungeonRules.Gate(id);
            Check.True(catalog.AvailableForCharacter(gate,character).Contains(id));
            var prepared=catalog.PreparedDefinitions().Where(row=>row.Id==id).ToArray();
            Check.Equal(id==100000214?4:1,prepared.Length);
            foreach(var maze in prepared)
            foreach(ushort stage in new ushort[]{1,2})
            {
                var definition=catalog.GetForCharacter(gate,id,character,0,[],4,maze.MazeIndex,stage)!;
                Check.Equal(maze.MazeIndex,definition.MazeIndex);Check.Equal((byte)4,definition.Difficulty);Check.Equal(stage,definition.ChallengeStage);
                Check.Equal((byte)100,definition.MinimumLevel);
                Check.Equal((ushort)8,definition.EntryFatigueCost);Check.Equal((ushort)0,definition.RoomFatigueCost);
                var room=definition.Rooms.Single(row=>row.X==definition.BossX&&row.Y==definition.BossY);
                var boss=room.Monsters.First(monster=>monster.Type==3&&!monster.Dummy&&monster.BlocksRoom);
                Check.True(boss.BlocksRoom);
                var run=new LocalDungeonState(Guid.NewGuid(),1,character.Id,LocalDungeonPhase.Ready,gate,[id],definition,maze.MazeIndex)
                    {RunId=Guid.NewGuid(),Room=room,RewardLevel=100,DungeonCleared=true};
                for(int at=0;at<room.Monsters.Length;at++)
                {
                    _=drops.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+at)),room.Monsters[at]);
                    _=materials.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+at)),room.Monsters[at]);
                }
                var pvfDrops=pvfRewards.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+Array.IndexOf(room.Monsters.ToArray(),boss))),boss,bound=>bound-1);
                var allow=PvfDifficultyAllowList(definition);
                Check.True(pvfDrops.Length>0,"PVF must provide at least one supported stackable row for this challenge variant");
                Check.True(pvfDrops.All(drop=>drop.PvfDungeonReward
                    &&drop.Template is {Kind:LocalItemKind.Stackable} template
                    &&allow.Contains(template.TemplateId)
                    &&drop.StackCount>0&&drop.StackCount<=template.StackLimit),
                    "Every ground reward must come from this variant's PVF allow-list and row quantity");
                _=paid.Plan(run,10);
                evidence.Add(new {id,definition.MazeIndex,definition.Difficulty,stage,definition.ResourceHash,Rooms=definition.Rooms.Length,
                    Monsters=definition.Rooms.Sum(row=>row.Monsters.Length),ClientUI="NOT_OBSERVED"});
            }
        }
        File.WriteAllText(Path.Combine(Program.Work,"farming-challenge-resources.json"),
            JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
    }
}
