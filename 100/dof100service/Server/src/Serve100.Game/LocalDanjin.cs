using System.Collections.Immutable;
using System.Text.Json;
using static Serve100.Game.LocalDanjinTables;

namespace Serve100.Game;

public sealed record LocalDanjinCommand(ushort Opcode,ushort Sequence,ushort Event,int Slot=0,int Count=1,ushort KeySlot=0):SessionCommand;
public sealed record LocalDanjinView(Guid Owner,long Epoch,ushort Actor,int Day,int Paid,int FreeDay,int[] Taken,
    int LastJar=-1,long LastTick=0):IModuleState;
public sealed record LocalDanjinDraw(byte Grade,uint Goods,uint Prize,int GoodsCount,int PrizeCount);
public sealed record LocalDanjinOutcome(string Status,LocalAccountSnapshot Account,LocalDanjinState? State=null,
    LocalDanjinView? View=null,LocalAssetsSnapshot? Assets=null,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>View==null?[]:Assets==null?[View]:[Account,Assets,View];
    public uint Prize {get;init;}
    public int Quantity {get;init;}
    public int[] Tiers {get;init;}=[];
    public LocalDanjinDraw[] Draws {get;init;}=[];
    public LocalItemAsset? Jar {get;init;}
    public bool SharedCost {get;init;}
    public string? Detail {get;init;}
}

public sealed class LocalDanjinState
{
    public int Day {get;set;}=-1;
    public int Week {get;set;}=-1;
    public int FreeDay {get;set;}=-1;
    public int Paid {get;set;}
    public uint[] Drawn {get;init;}=new uint[4];
    public int Power {get;set;}
    public int[] Taken {get;init;}=new int[12];
    public int[] Progress {get;init;}=new int[12];
    public int[] Regular {get;init;}=new int[9];
    public int Claimed {get;set;}
    public Guid Session {get;set;}
    public long Epoch {get;set;}
    public long Since {get;set;}
    public static LocalDanjinState Read(string? raw)
    {
        if(raw==null)return new();
        try
        {
            if(JsonSerializer.Deserialize<LocalDanjinState>(raw) is {Drawn.Length:4,Progress.Length:12,Taken.Length:12,
                Regular.Length:9,Paid:>=0,Power:>=0} state&&state.Taken.All(t=>t is >=0 and <=9))return state;
            throw new InvalidDataException("Invalid Danjin state");
        }
        catch(JsonException ex){throw new InvalidDataException("Invalid Danjin state",ex);}
    }
    public void Visit(DateTimeOffset now,bool journey)
    {
        var date=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date);
        int day=date.DayNumber,week=day-((int)date.DayOfWeek+3)%7;
        if(day<Day)throw new InvalidDataException("Invalid Danjin account day");
        if(day>Day){Day=day;Claimed&=~15;Array.Clear(Regular,0,4);}
        if(week>Week){Week=week;Claimed&=15;Array.Clear(Regular,4,5);}
        if(journey&&Regular[0]==0){Regular[0]=1;Regular[4]++;Progress[0]++;}
        Summarize();
    }
    private void Summarize()
    {
        Regular[3]=PeriodTasks.Take(3).Count(t=>Regular[t.Slot]>=t.Goal);
        Regular[8]=PeriodTasks.Skip(4).Take(4).Count(t=>Regular[t.Slot]>=t.Goal);
    }
    public void Record(IEnumerable<LocalActivityFact> facts)
    {
        foreach(var f in facts)
        {
            switch(f.Type)
            {
                case 8:Progress[1]+=f.Amount;Regular[2]+=f.Amount;break;
                case 5:Progress[2]+=f.Amount;Regular[1]+=f.Amount;Regular[5]+=f.Amount;break;
                case LocalActivityFacts.DanjinEpic:Progress[3]+=f.Amount;break;
                case LocalActivityFacts.DungeonClear:
                    if(AirRoute.Contains(f.Dungeon))Progress[4]++;
                    if(Growth.Contains(f.Dungeon)){Progress[8]++;Regular[6]++;}
                    break;
                case 22:Progress[5]+=f.Amount;break;
                case LocalActivityFacts.DanjinGold:Progress[7]++;break;
                case 20:Progress[9]+=f.Amount;Regular[7]+=f.Amount;break;
                case 6:Progress[10]+=f.Amount;break;
                case 4:Progress[11]+=f.Amount;break;
            }
        }
        Summarize();
    }
    public uint EnergyMask=>(1u<<Energy.Count(row=>row.Threshold<=Paid))-1;
    public ushort Completed=>(ushort)Gifts.Count(row=>row.Slot%3==2&&row.Power<=Power);
    internal List<(uint Id,int Count)> Claim(ushort id,int slot,LocalDanjinView view)
    {
        List<(uint Id,int Count)> rewards=[];
        int increase;
        if(id==312&&(uint)slot<PeriodTasks.Length)
        {
            var mission=PeriodTasks[slot];
            if((Claimed&(1<<slot))!=0||Regular[slot]<mission.Goal)throw LocalUseItemRules.Refuse("任务未达标或本期已领取。");
            Claimed|=1<<slot;
            rewards.Add((mission.Item,mission.Count));
            increase=mission.Power;
        }
        else if(id==389&&(uint)slot<Tasks.Length)
        {
            var challenge=Tasks[slot];
            int index=Taken[slot];
            if(index!=view.Taken[slot]||index>=challenge.Goals.Length||Progress[slot]<challenge.Goals[index])
                throw LocalUseItemRules.Refuse("请按当前挑战目标领取探索度。");
            increase=challenge.Power[index];
            Taken[slot]++;
        }
        else throw LocalUseItemRules.Refuse("请重新选择任务。");
        foreach(var gift in Gifts.Where(g=>g.Power>Power&&g.Power<=Power+increase))rewards.Add((gift.Item,gift.Quantity));
        Power=checked(Power+increase);
        return rewards;
    }
}

public interface ILocalDanjinStore:ILocalAssetsStore
{
    Task<(string? Raw,LocalDanjinState State)> ReadDanjinAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareDanjinAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,string? previous,LocalDanjinState state,CancellationToken token);
}
