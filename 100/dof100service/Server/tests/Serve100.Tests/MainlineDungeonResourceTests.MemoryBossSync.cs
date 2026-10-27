using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task MemoryBossSync()
    {
        static LocalDungeonRoom Room(byte x,byte y,uint code,byte type=0,bool blocks=true)
            =>new(x,y,checked((uint)(100000383+x+y*10)),[new(code,135,type,blocks)]);
        var start=Room(0,0,9000);
        var named218=Room(1,0,107002218);
        var named220=Room(0,1,107002220);
        var named222=Room(1,1,107002222);
        var final=new LocalDungeonRoom(2,0,100000383,[new(107002219,135,3),new(107002221,135,3),new(107002223,135,3)]);
        var definition=new LocalDungeonDefinition(100000177,98,0,2,0,start)
            {Rooms=[start,named218,named220,named222,final]};
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[100000177],definition,7)
            {ActorFirst=402,Room=final};
        ushort actor218=LocalDungeonNavigation.ActorBase(run with {Room=named218});
        ushort actor220=LocalDungeonNavigation.ActorBase(run with {Room=named220});
        var prepared=run with {DeadActors=[checked((ushort)(actor218)),checked((ushort)(actor220))]};
        var selected=LocalDungeonNavigation.PrepareMemoryLandBossRoom(prepared,final);
        Check.Equal(1,selected.Monsters.Count(monster=>monster.Type==3&&!monster.Dummy));
        Check.Equal((uint)107002223,selected.Monsters.Single(monster=>monster.Type==3&&!monster.Dummy).Code);
        Check.Equal(2,selected.Monsters.Count(monster=>monster.Dummy&&!monster.BlocksRoom));

        ushort selectedFinal=checked((ushort)(LocalDungeonNavigation.ActorBase(prepared)+2));
        var allDead=prepared with {DeadActors=prepared.DeadActors.Add(selectedFinal)};
        // A final Boss that was already consumed is rendered as an empty,
        // non-blocking slot on a scene replay and cannot drop again.
        var replay=LocalDungeonNavigation.PrepareMemoryLandBossRoom(allDead,final);
        Check.True(replay.Monsters.All(monster=>monster.Type!=3||monster.Dummy));
        return Task.CompletedTask;
    }
}
