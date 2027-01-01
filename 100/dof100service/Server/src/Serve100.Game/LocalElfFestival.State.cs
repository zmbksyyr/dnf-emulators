// 典藏 1.7 FreshRoot 的战歌、世界树、精灵之森、宝戒共用账号进度。
// 各操作基于只读快照，扣料、奖品、进度在同一份事务中提交。
using System.Numerics;
using System.Security.Cryptography;

namespace Serve100.Game;

public static partial class LocalElfFestival
{
    private sealed record ElfSong
    {
        public long Revision { get; init; }
        public int Day { get; init; } = -1;
        public int Entries { get; init; }
        public int BonusEntries { get; init; }
        public int Research { get; init; }
        public Guid Play { get; init; }
        public int Character { get; init; }
        public int Cleared { get; init; }
        public int Best { get; init; }
        internal ElfSong At(int day) => Day<day ? this with { Day=day,Entries=0,BonusEntries=0,
            Play=Guid.Empty,Character=0,Cleared=0 } : this;
    }

    private sealed record Ring(int Character,int Set,int[] Gems,int Remaining,long Until,long Revision)
    {
        internal ElfFestivalRules.Effect Effect => ElfFestivalRules.Effects.Single(x=>x.Id==Set);
        internal bool Active(long now) => Effect.Kind=="expire_time" ? now<Until : Remaining>0;
        // The original workshop rule 2 applies to the whole account.
        // Character records the maker only. All four effects expire together.
        internal Ring Advance(uint dungeon,int raid)
        {
            if (Remaining<=0) return this;
            bool spent=Effect.Kind switch
            {
                "dungeon_end"=>Effect.Dungeons.Contains(dungeon),
                "raid_clear"=>raid>0 && Effect.Raids.Contains(raid),
                _=>false
            };
            return spent ? this with {Remaining=Remaining-1,Revision=checked(Revision+1)} : this;
        }
    }

    private sealed partial record Festival
    {
        public ElfSong Song { get; init; } = new();
        public Ring? ActiveRing { get; init; }
        public ulong FoundSets { get; init; }
    }

    private static ElfSong? CountDefenseEntry03(ElfSong song,long revision,int day,int character,Guid play)
    {
        if (song.Revision!=revision || song.Day!=day || song.Play!=Guid.Empty ||
            song.Entries>=(long)ElfFestivalRules.SongDaily+song.BonusEntries) return null;
        return song with {Play=play,Character=character,Entries=song.Entries+1,
            Cleared=0,Revision=checked(song.Revision+1)};
    }

    // 本版组合 11 到 45 对应图鉴第 0 到 34 位，最后三个组合也要保留。
    private const ulong JewelAlbumMask=(1UL<<35)-1;
    private static ulong JewelAlbum(ulong sets) => sets & JewelAlbumMask;

    private sealed partial record TreeFacts
    {
        public int Day { get; init; } = -1;
        public int Week { get; init; } = -1;
        public int ForestToday { get; init; }
        public int ForestWeek { get; init; }
        public int ForestAll { get; init; }
        public bool FinalStage { get; init; }
        public int CraftToday { get; init; }
        public int CraftWeek { get; init; }
        public int CraftAll { get; init; }
        public ulong Sets { get; init; }
        public int SongToday { get; init; }
        public int SongDays { get; init; }
        public int Round30Week { get; init; }
        public int Round30All { get; init; }
        public int Bosses { get; init; }
        public int LastLogin { get; init; } = -1;
        public int LoginWeek { get; init; }
        public int LoginAll { get; init; }
        public int ProperToday { get; init; }
        public int ProperAll { get; init; }
        public int RaidWeek { get; init; }
        public int RaidAll { get; init; }
        public int Points { get; init; }
        public uint DailyMask { get; init; }
        public uint WeeklyMask { get; init; }
        public uint ChallengeMask { get; init; }
        public uint PointMask { get; init; }

        internal TreeFacts At(int day)
        {
            // DateOnly 的第 0 天是周一，周四为第 3 天。周四早 6 点换周。
            int week = (day - 3) / 7;
            var facts = Week < week ? this with { Week=week, ForestWeek=0, CraftWeek=0,
                Round30Week=0, WeeklyMask=0, RaidWeek=0, LoginWeek=0 } : this;
            return facts.Day < day ? facts with { Day=day, ForestToday=0, CraftToday=0,
                SongToday=0, DailyMask=0, ProperToday=0 } : facts;
        }

        internal TreeFacts Forest(bool reward, bool final) => this with
        {
            FinalStage = FinalStage || final,
            ForestToday = ForestToday + (reward ? 1 : 0),
            ForestWeek = ForestWeek + (reward ? 1 : 0),
            ForestAll = ForestAll + (reward ? 1 : 0)
        };
    }

    private sealed record ForestProgress
    {
        public long Revision { get; init; }
        public Guid LastRun { get; init; }
        public int Day { get; init; } = -1;
        public int Chances { get; init; }
        public uint Cleared { get; init; }
        public uint FirstSent { get; init; }

        // Each known day adds one chance, up to three. No retroactive grants on first visit.
        internal int Available(int day) => Day < 0 ? ElfForest.Daily :
            Math.Min(ElfForest.Capacity, Chances + Math.Max(0,day - Day) * ElfForest.Daily);
    }

    private sealed partial record Festival
    {
        public ForestProgress Forest { get; init; } = new();
        public TreeFacts Tree { get; init; } = new();
        public long LastClearChar { get; init; }
        public long LastClearEntry { get; init; }

        // Compute both parts of one durable write. No mutation of the snapshot:
        // an interrupted save must not spend a chance.
        internal (Festival Next,uint Box)? FinishForest(ForestClear run,int day,bool trackTree)
        {
            var old=Forest;
            var stage=run.Stage;
            if (!run.Won || run.Id==old.LastRun || run.Revision!=old.Revision ||
                old.Day>day || !stage.Unlocked(old.Cleared)) return null;
            uint bit=1u<<stage.Index;
            int left=old.Available(day);
            uint box=left<=0 ? 0 : (old.FirstSent&bit)==0 ? stage.FirstBox : stage.RepeatBox;
            var after=old with
            {
                Day=day, LastRun=run.Id, Revision=checked(old.Revision+1),
                Cleared=old.Cleared|bit, Chances=left-(box>0 ? 1 : 0),
                FirstSent=box>0 ? old.FirstSent|bit : old.FirstSent
            };
            var tree=trackTree && day>=Tree.Day
                ? Tree.At(day).Forest(box>0,stage.Index==19) : Tree;
            return (this with { Forest=after, Tree=tree },box);
        }
    }

    private static int FestivalDay(DateTimeOffset now) =>
        DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6)).DayNumber;

    private sealed record ShopCount(int Period, int Quantity);
    private sealed partial record Festival
    {
        public Dictionary<uint,ShopCount> Elder { get; init; } = new();
    }

    private sealed partial record TreeFacts
    {
        internal int Count(ElfFestivalRules.Mission rule,Festival account) =>
            (rule.Group,rule.Kind) switch
            {
                ("daily","proper dungeon clear") => ProperToday,
                ("daily","defense play") => SongToday,
                ("daily","30 sec dungeon reward") => ForestToday,
                ("daily","jewel craft play") => CraftToday,
                ("weekly","login") => LoginWeek,
                ("weekly","defense last stage") => Round30Week,
                ("weekly","30 sec dungeon reward") => ForestWeek,
                ("weekly","jewel craft play") => CraftWeek,
                ("challenge","login") => LoginAll,
                ("challenge","proper dungeon clear") => ProperAll,
                ("challenge","raid clear") => RaidAll,
                ("challenge","defense play") => SongDays,
                ("challenge","defense boss") => Bosses,
                ("challenge","defense last stage") => Round30All,
                ("challenge","jewel craft play") => CraftAll,
                // 仅统计世界树开放期间发现、同时存在于本账号图鉴的组合。
                ("challenge","jewel craft recipe") => BitOperations.PopCount(JewelAlbum(Sets & account.FoundSets)),
                ("challenge","30 sec dungeon reward") => ForestAll,
                ("challenge","30 sec dungeon stage") => FinalStage ? 20 :
                    Math.Min(19,BitOperations.PopCount(account.Forest.Cleared)),
                _ => 0
            };
    }

    private sealed partial record Festival
    {
        public Defense03? Defense { get; init; }
        public int LeafDay03 { get; init; }=-1;
        public int LeafThrough03 { get; init; }
    }

    // 本局科技每波推进。研究表第 3 列是剩余回合，第 7 列指向 obj cost value 的五种资源。
    // 不能按研究回合数扣玩家的研究点道具。
    private sealed record Defense03
    {
        public Guid Play { get; init; }
        public int Cleared { get; init; }
        public long Started { get; init; }
        public int[] Money { get; init; }=new int[5];
        public int[] Troops { get; init; }=new int[9];
        public int[] Buildings { get; init; }=new int[11];
        public int[] Choices { get; init; }=[];
        public int[] Done { get; init; }=[];
        public Dictionary<int,int> Learning { get; init; }=new();

        public static Defense03 Begin(ElfSong song)
        {
            var cash=new int[5];
            var values=ElfDefenseTable.Resources;
            for (int i=0;i<values.Length;i+=2) cash[values[i]]=values[i+1];
            return new Defense03
            {
                Play=song.Play, Money=cash,
                Done=ElfFestivalRules.Research.Where(n=>n[2]==0 && n[1]<0).Select(n=>n[0]).ToArray()
            }.Credit(song.Research);
        }

        public Defense03 Credit(int n)
        {
            if (n<=0) return this;
            var cash=(int[])Money.Clone();
            cash[ElfDefenseTable.EventResource]=checked(cash[ElfDefenseTable.EventResource]+n);
            return this with {Money=cash};
        }

        public int Variant(int kind,int tag) => ElfFestivalRules.Research
            .Where(n=>n[3]==kind && n[4]==tag && Done.Contains(n[0]))
            .Select(n=>n[5]).DefaultIfEmpty(0).Max();

        private int ResearchState(int[] rule)
        {
            if (Done.Contains(rule[0])) return 4;
            if (Learning.ContainsKey(rule[0])) return 3;
            if (rule[1]>=0 && !Done.Contains(rule[1])) return 1;
            // 同一前置节点、同一兵种或建筑的分支二选一。不同建筑的共用前置不互斥。
            if (rule[1]>=0 && ElfFestivalRules.Research.Any(n=>n[0]!=rule[0] && n[1]==rule[1] &&
                n[3]==rule[3] && n[4]==rule[4] && (Done.Contains(n[0]) || Learning.ContainsKey(n[0]))))
                return 1;
            return 2;
        }

        private int[]? Spend(int price)
        {
            var cost=ElfDefenseTable.Prices.SingleOrDefault(p=>p.Id==price)?.Resources;
            if (cost==null || cost.Length!=Money.Length) return null;
            int[] result=(int[])Money.Clone();
            for (int i=0;i<result.Length;i++)
            {
                if (cost[i]<0 || result[i]<cost[i]) return null;
                result[i]-=cost[i];
            }
            return result;
        }

        public Defense03? Study(int node)
        {
            var rule=ElfFestivalRules.Research.SingleOrDefault(n=>n[0]==node);
            if (Started!=0 || rule==null || rule[2]<=0 || ResearchState(rule)!=2 ||
                Spend(rule[6]) is not {} cash) return null;
            return this with {Money=cash,Learning=new(Learning){[node]=rule[2]}};
        }

        private IEnumerable<(ElfDefenseTable.Effect Effect,int Count)> Bonuses()
        {
            for (int i=0;i<Buildings.Length;i++)
            {
                if (Buildings[i]==0) continue;
                int variant=Variant(0,i);
                var building=ElfDefenseTable.Buildings.Single(b=>b.Tag==i && b.Variant==variant);
                int id=building.Fields[12];
                if (id>0) yield return (ElfDefenseTable.Effects.Single(e=>e.Id==id),Buildings[i]);
            }
            foreach (int pick in Choices)
            {
                int id=ElfDefenseTable.Choices.Single(x=>x.Id==pick).EffectId;
                yield return (ElfDefenseTable.Effects.Single(e=>e.Id==id),1);
            }
        }

        private int Population()
        {
            int population=ElfDefenseTable.InitialPopulation;
            foreach (var (effect,count) in Bonuses())
                if (effect.Kind=="population") population+=effect.Values[1]*count;
            return Math.Min(ElfDefenseTable.MaxPopulation,population);
        }

        public Defense03? Place(int kind,int tag,int variant)
        {
            if (Started!=0 || kind is not (0 or 1) || tag<0 ||
                tag>=(kind==0?Buildings.Length:Troops.Length) ||
                variant<1 || Variant(kind,tag)!=variant) return null;
            int[]? table=kind==0
                ? ElfDefenseTable.Buildings.SingleOrDefault(x=>x.Tag==tag && x.Variant==variant)?.Fields
                : ElfDefenseTable.Recruits.SingleOrDefault(x=>x.Tag==tag && x.Variant==variant)?.Fields;
            if (table==null || !Done.Contains(table[10]) || Spend(table[11]) is not {} cash) return null;
            if (kind==1 && Troops.Sum()>=Population()) return null;
            var lines=(int[])(kind==0?Buildings:Troops).Clone();
            lines[tag]++;
            return kind==0 ? this with {Buildings=lines,Money=cash} : this with {Troops=lines,Money=cash};
        }

        // 原窗发回各类剩余数。只扣减本局已招募和已建造数量，款项、等级、奖励均来自服务端表。
        private int[]? Survivors(byte[] body,int start,int kind,int[] counts)
        {
            var left=new int[counts.Length];
            for (int i=0;i<left.Length;i++)
            {
                int at=start+i*12;
                int n=BitConverter.ToInt32(body,at+4);
                if (n<0 || n>counts[i] || (n>0 &&
                    (BitConverter.ToInt32(body,at)!=i || BitConverter.ToInt32(body,at+8)!=Variant(kind,i))))
                    return null;
                left[i]=n;
            }
            return left;
        }

        public Defense03? Win(byte[] body,int round,long now)
        {
            if (round!=Cleared+1 || Started<=0 || now<Started ||
                Survivors(body,17,1,Troops) is not {} troops ||
                Survivors(body,125,0,Buildings) is not {} buildings) return null;
            var updated=this with {Troops=troops,Buildings=buildings,Cleared=round,Started=0};
            var remaining=new Dictionary<int,int>();
            var learned=new List<int>(Done);
            foreach (var (node,turns) in Learning)
            {
                if (turns>1) remaining.Add(node,turns-1);
                else learned.Add(node);
            }
            int[] stock=(int[])Money.Clone();
            foreach (var (effect,count) in updated.Bonuses())
            {
                if (effect.Kind!="resource") continue;
                for (int i=0;i<effect.Values.Length;i+=2)
                    stock[effect.Values[i]]=checked(stock[effect.Values[i]]+effect.Values[i+1]*count);
            }
            int[] stage=ElfFestivalRules.SongStageValues[round-1];
            for (int i=0;i<stock.Length;i++) stock[i]=checked(stock[i]+stage[i+1]);
            int[] picks=Choices;
            if (stage[6]==99 && picks.Length<7)
            {
                // 本版 99 为随机道具。无权重字段，暂按表内 22 个条目等概率抽取。
                var table=ElfDefenseTable.Choices;
                picks=[..picks,table[RandomNumberGenerator.GetInt32(table.Length)].Id];
            }
            return updated with {Money=stock,Learning=remaining,Done=learned.ToArray(),Choices=picks};
        }

        public byte[] Projection(ElfSong song)
        {
            byte[] data=new byte[981];
            void I(int pos,int n) => BitConverter.GetBytes(n).CopyTo(data,pos);
            void H(int pos,int n) => BitConverter.GetBytes(checked((short)n)).CopyTo(data,pos);
            data[2]=(byte)Population();
            data[4]=(byte)Math.Clamp((long)ElfFestivalRules.SongDaily+song.BonusEntries-song.Entries,0,255);
            data[6]=(byte)Math.Clamp(song.Best,0,ElfFestivalRules.SongStages);
            for (int i=0;i<100;i++)
            {
                int start=7+i*7;
                if (i>=ElfFestivalRules.Research.Length) {H(start,-1);I(start+3,1);continue;}
                int[] rule=ElfFestivalRules.Research[i];
                H(start,rule[0]);
                data[start+2]=(byte)Learning.GetValueOrDefault(rule[0]);
                I(start+3,ResearchState(rule));
            }
            for (int i=0;i<5;i++) I(707+i*4,Money[i]);
            void Roster(int start,int kind,int[] group)
            {
                for (int i=0;i<group.Length;i++)
                {
                    I(start,i);I(start+4,group[i]);I(start+8,Variant(kind,i));
                    start+=12;
                }
            }
            Roster(727,1,Troops);
            Roster(835,0,Buildings);
            for (int i=0;i<7;i++) H(967+2*i,i<Choices.Length?Choices[i]:-1);
            return data;
        }
    }
    private sealed record ForestClear(ElfForest.Stage Stage, Guid Id, long Revision, bool Won);
}
