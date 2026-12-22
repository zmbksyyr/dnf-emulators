using System.Collections.Immutable;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public static class LocalWeiyangCatalog
{
    private const int Budget=1048576;

    public static LocalWeiyangRules? Load(PvfResourceProvider resources)
    {
        try
        {
            CheckTickets(resources.ReadText(LocalWeiyangDropCatalog.Root+"compassdata.etc",Budget));
            var data=LocalWeiyangDropCatalog.Load(resources);
            // 656 个副本按需解析，用到哪张票才读哪个副本。
            return new(data,ticket=>Route(resources,data,ticket));
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }

    /// <summary>逐行核对编号规则：每行是 票、副本、组队、损坏、退回的票、试炼、可交易。</summary>
    private static void CheckTickets(string text)
    {
        var floors=Blocks(text,"floor");
        if(floors.Length!=LocalWeiyangTicket.Floors)throw new InvalidDataException("Unexpected Weiyang floors");
        for(int i=0;i<floors.Length;i++)
        {
            var numbers=floors[i][(floors[i].IndexOf("[upgrade info]",StringComparison.Ordinal)+14)..]
                .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            var rows=numbers.Skip(4).Select(uint.Parse).Chunk(7).ToArray();
            if(rows.Length!=(i<5?22:42)||rows[^1].Length!=7)throw new InvalidDataException($"Unexpected compass rows {i+1}");
            foreach(var row in rows)
            {
                if(LocalWeiyangTicket.Find(row[0]) is not {} ticket||ticket.Floor!=i+1||ticket.Dungeon!=row[1]||ticket.Party!=(row[2]==1)
                    ||ticket.Broken!=(row[3]==1)||ticket.Special!=(row[5]==1)||!ticket.Special&&ticket.Tradable!=(row[6]==1)
                    ||(ticket.Returned==0?ticket.Item:ticket.Returned)!=row[4]
                    ||ticket.OptionCount!=Scalar(floors[i],"option count",-1)||ticket.Altars!=Scalar(floors[i],"alter count",-1)
                    ||ticket.RequiredPower!=Scalar(floors[i],"odd power require",-1)
                    ||ticket.ExtraCommonLimit!=int.Parse(numbers[0])||ticket.PowerStep!=int.Parse(numbers[1]))
                    throw new InvalidDataException($"Compass rule changed {row[0]}");
            }
        }
    }

    private static LocalWeiyangRoute Route(PvfResourceProvider resources,LocalWeiyangData data,LocalWeiyangTicket ticket)
    {
        var maps=resources.ReadIndex("map",Budget);
        var monsters=resources.ReadIndex("monster",Budget);
        string text=resources.ReadText(resources.ReadIndex("dungeon",Budget).Entries[ticket.Dungeon],Budget);
        string list=Section(text,"miang devil palace monster list");
        ImmutableArray<uint> Codes(string tag)=>[..list.Split('[').Where(x=>x.StartsWith(tag+"]",StringComparison.Ordinal))
            .SelectMany(x=>Integers(x[(tag.Length+1)..])).Select(x=>(uint)x)];
        var common=Codes("common");
        var follower=Codes("follower");
        var altars=ImmutableHashSet<(byte,byte)>.Empty;
        if(!ticket.Special)
        {
            // [follower] 在怪物表里也出现一次，只能在数量段内取。
            string count=text[text.IndexOf("[miang devil palace monster count]",StringComparison.Ordinal)..];
            int Count(string tag){string rest=count[(count.IndexOf(tag,StringComparison.Ordinal)+tag.Length)..];return Integers(rest[..rest.IndexOf('[')]).Single();}
            if((Count("[common]"),Count("[follower]"))!=(ticket.BaseCount.Common,ticket.BaseCount.Follower))
                throw new InvalidDataException($"Weiyang population changed {ticket.Dungeon}");
            altars=Integers(Section(text,"miang devil palace alter map list")).Chunk(2).Select(x=>((byte)x[0],(byte)x[1])).ToImmutableHashSet();
            if(common.IsEmpty||follower.IsEmpty||altars.Count<ticket.BaseCount.Follower
                ||common.Concat(follower).Any(code=>!monsters.Entries.ContainsKey(code)))
                throw new InvalidDataException($"Weiyang monster list changed {ticket.Dungeon}");
        }
        var chances=text.Split("[maze chance rate]").Skip(1).Select(x=>Integers(x[..x.IndexOf('[')]).Single()).ToImmutableArray();
        if(chances.IsEmpty)chances=[100];
        var table=new LocalWeiyangDropTable(data,ticket,common.ToImmutableHashSet(),follower.ToImmutableHashSet());
        var mazes=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(chances.Length);
        for(int index=0;index<chances.Length;index++)
        {
            var definition=LocalDungeonCatalog.ParseDefinition(ticket.Dungeon,text,id=>resources.ReadDungeonMapText(maps.Entries[id],Budget),
                code=>monsters.Entries.ContainsKey(code),index,mainline:true);
            if(definition is not {MinimumLevel:100,Difficulty:1,DisableClearReward:true}||!definition.Start.Monsters.IsEmpty
                ||!definition.Rooms.Any(r=>r.X==definition.BossX&&r.Y==definition.BossY&&r.Monsters.Any(m=>m is {Type:3,BlocksRoom:true}))
                ||altars.Any(cell=>!definition.Rooms.Any(r=>(r.X,r.Y)==cell)))
                throw new InvalidDataException($"Unexpected Weiyang rooms {ticket.Dungeon}/{index}");
            LocalMainlineDungeonCatalog.RequireReachable(definition);
            mazes.Add(definition with {DisableDrops=true,DisableExperience=true,UsesOrdinaryRewards=false,
                UsesOrdinaryMonsterDrops=false,WeiyangDrops=table});
        }
        return new(mazes.MoveToImmutable(),chances,common,follower,altars);
    }
}
