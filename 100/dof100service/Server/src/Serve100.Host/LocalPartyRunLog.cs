using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>
/// 把同队同一局合成一条通关或放弃记录。队员离开后，其余人的队伍名单会随之缩短，
/// 所以在这一局第一次有人离开或通关时记下完整名单。
/// </summary>
internal sealed class LocalPartyRunLog
{
    private sealed class Entry(uint dungeon,uint seed,DateTimeOffset at)
    {
        public uint Dungeon {get;}=dungeon;
        public uint Seed {get;}=seed;
        public DateTimeOffset At {get;}=at;
        public Dictionary<ushort,GmClearMember> Members {get;}=[];
        public bool Done {get;set;}
    }
    private readonly List<Entry> entries=[];

    /// <summary>返回应写进记录的全部队员；已经记过，或放弃时队里还有人在打，返回 null。</summary>
    public GmClearMember[]? Take(LocalDungeonState run,GmClearMember self,bool abandoned,
        IReadOnlyCollection<(GmClearMember Member,LocalDungeonState? Run)> online,DateTimeOffset now)
    {
        entries.RemoveAll(row=>now-row.At>TimeSpan.FromHours(3));
        uint dungeon=run.Definition!.Id;
        bool Same(LocalDungeonState? other)=>other is {Definition:{} definition}&&definition.Id==dungeon&&other.Seed==run.Seed;
        var entry=entries.LastOrDefault(row=>row.Dungeon==dungeon&&row.Seed==run.Seed&&row.Members.ContainsKey(self.Character));
        if(entry is null)
        {
            if(run.PartyMemberCount<=1||run.PartyActors.Count<=1)return [self];
            entries.Add(entry=new(dungeon,run.Seed,now));
            entry.Members[self.Character]=self;
            foreach(var (member,_) in online)
                if(run.PartyActors.Contains(member.Character))entry.Members.TryAdd(member.Character,member);
        }
        if(entry.Done||abandoned&&online.Any(row=>row.Member.Character!=self.Character
            &&entry.Members.ContainsKey(row.Member.Character)&&Same(row.Run)))return null;
        entry.Done=true;
        return entry.Members.Values.OrderBy(row=>row.Character!=self.Character).ThenBy(row=>row.Character).ToArray();
    }
}
