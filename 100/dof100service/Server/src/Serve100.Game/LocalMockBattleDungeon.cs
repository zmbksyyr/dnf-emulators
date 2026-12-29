using System.Diagnostics;
using static Serve100.Game.LocalMockBattleRules;
using static Serve100.Game.MonsterMockBattleCN;

namespace Serve100.Game;

// DNF100CN-Perfect fe7b0a06, GameServer.MonsterMockBattle.cs. Only the account
// transaction can commit the resulting book and inventory changes.
public static class LocalMockBattleDungeon
{
    private static bool FirstClear(MockBattleBook book,WorldDef world)=>world.Type switch
    {
        "scenario"=>!book.StoryCleared[world.Index],
        "ordeal tower"=>(world.Index-50)/4==book.OrdealFloor&&book.OrdealStageCleared[(world.Index-50)%4]==0,
        _=>false
    };

    public static Run? Begin(MockBattleBook book,string account,int character,WorldDef world,int modeParam,MockOpponent? opponent)
    {
        if(!book.Initialized||FindWorldByDungeon(world.DungeonId)!=world)return null;
        bool versus=world.Type is "pvp" or "friendly pvp" or "rank pvp";
        if(versus!=(opponent!=null)||!versus&&!MapMonsters.ContainsKey(world.MapId))return null;
        if(world.Type=="scenario"&&world.Index>0&&!book.StoryCleared[world.Index-1])return null;
        if(world.Type=="ordeal tower"&&(world.Index-50)/4>book.OrdealFloor)return null;
        if(book.ActionPoint<(FirstClear(book,world)?world.BeginningAp:world.DuplicateAp))return null;
        var spawns=BuildSpawns(book,world,opponent,out var friendly,out var hostile);
        if(friendly.Count==0||hostile.Count==0)return null;
        return new Run
        {
            Account=account,Character=character,World=world,ModeParam=modeParam,Opponent=opponent,
            Spawns=spawns,PlayerActorIds=friendly,EnemyActorIds=hostile
        };
    }

    // DGN: 1x2, start (0,0), boss (0,1). PVP sends both teams through N1813.
    // Story and tower enemies are map actors, in the exact order used by N29.
    public static LocalDungeonState Scene(LocalAccountSnapshot account,Run run)
    {
        var world=run.World;
        var monsters=MapMonsters.GetValueOrDefault(world.MapId)??[];
        var room=new LocalDungeonRoom(0,0,world.MapId,[..monsters.Select(code=>new LocalDungeonMonster(code,95,0))],0);
        var definition=new LocalDungeonDefinition(world.DungeonId,1,0,0,1,room)
        {
            Rooms=[room],Difficulty=1,BasisLevel=95,EventDungeon=true,DisableExperience=true,DisableClearReward=true,DisableDrops=true
        };
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Loading,-1,[world.DungeonId],
            definition,(uint)Random.Shared.Next(1,int.MaxValue))
        {
            RunId=Guid.NewGuid(),MockBattle=run,Room=room,ActorFirst=1001,RequestedDungeon=world.DungeonId,
            StartedAtTimestamp=Stopwatch.GetTimestamp(),Visited=[(0,0)]
        };
    }

    public static (MockBattleBook Book,(uint ItemId,int Count)[] Grants) Settle(
        MockBattleBook book,Run run,bool won,long nowSec)
    {
        if(run.Settled||won&&!run.EnemyActorIds.SetEquals(run.KilledEnemies))
            throw new InvalidOperationException("Mock battle has no new confirmed result");
        var world=run.World;
        bool first=FirstClear(book,world);
        bool forfeit=!won&&!run.PlayerActorIds.SetEquals(run.KilledPlayers);
        int ap=forfeit&&world.Type is "scenario" or "ordeal tower"?0:first?world.BeginningAp:world.DuplicateAp;
        if(book.ActionPoint<ap)throw new InvalidOperationException("Mock battle entry cost is no longer available");
        book=book with
        {
            ActionPoint=book.ActionPoint-ap,
            LastRecoverUtcSec=book.ActionPoint>=MaxActionPoint&&ap>0?nowSec:book.LastRecoverUtcSec,
            TutorialMask=book.TutorialMask|2,Revision=checked(book.Revision+1)
        };
        if(ap>0)for(int i=0;i<=3;i++)book=IncrementAch(book,i,ap,daily:true);
        // C42 or a surrendered C46 is not evidence of a completed match. Debit
        // applicable entry cost, but never mint loss rewards on a free rank exit.
        if(forfeit)return (book,[]);
        List<(uint ItemId,int Count)> grants=[];
        int coins=0,tokens=0;
        void Add(Reward reward)
        {
            coins+=reward.MonsterCoin;
            tokens+=reward.OrdealToken;
            grants.AddRange(reward.Items);
        }
        switch(world.Type)
        {
            case "scenario" when won:
                Add(first?world.Beginning:world.Duplicate);
                bool[] story=[..book.StoryCleared];
                story[world.Index]=true;
                book=book with {StoryCleared=story};
                for(int i=0;i<5;i++)
                    if(Achievements[i].Target==world.DungeonId)book=IncrementAch(book,i,1);
                break;
            case "ordeal tower" when won:
                Add(first?world.Beginning:world.Duplicate);
                if(first)
                {
                    byte[] cleared=[..book.OrdealStageCleared];
                    cleared[(world.Index-50)%4]=1;
                    int floor=book.OrdealFloor;
                    if(cleared.All(value=>value!=0))
                    {
                        Add(world.Hidden);
                        floor++;
                        cleared=new byte[4];
                        if(floor==10)book=IncrementAch(book,12,1);
                    }
                    book=book with {OrdealFloor=floor,OrdealStageCleared=cleared};
                }
                break;
            case "pvp":
                int baseCoins=Math.Max(5,run.Opponent!.TotalGrade)*(won?12:4);
                coins+=baseCoins+baseCoins*PvpReinforceBonusPercent(run.Opponent.ReinforceSum)/100;
                if(won)
                {
                    book=book with {PvpDailyCount=checked(book.PvpDailyCount+1)};
                    grants.Add((EventCoin,5));
                }
                break;
            case "rank pvp":
                int delta=ComputeRankDelta(book.RankPoint,run.Opponent!.RankPoint,won);
                book=book with {RankPoint=Math.Max(0,book.RankPoint+delta),
                    RankWins=book.RankWins+(won?1:0),RankLosses=book.RankLosses+(won?0:1)};
                book=IncrementAch(book,7,1);
                if(won)book=IncrementAch(book,8,1);
                if(book.RankPoint>=5591)book=IncrementAch(book,9,1);
                coins+=won?120:40;
                grants.Add((EventCoin,won?10:3));
                break;
        }
        if(won&&world.Type!="friendly pvp")
            foreach(int synergy in book.ActiveAttackSynergies())book=IncrementAch(book,14+synergy,1);
        book=book with {MonsterCoin=Math.Min(9_999_999,book.MonsterCoin+coins),OrdealToken=checked(book.OrdealToken+tokens)};
        return (book,[..grants.GroupBy(row=>row.ItemId).Select(g=>(g.Key,g.Sum(row=>row.Count)))]);
    }
}
