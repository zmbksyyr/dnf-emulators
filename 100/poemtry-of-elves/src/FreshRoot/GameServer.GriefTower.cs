#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

// Only the current grief tower, not the closed despair tower or seasonal events.
internal static class GriefTowerCN
{
    internal const uint First=5115;
    internal static bool Handles(uint dungeon) => dungeon is >=First and <=5214;
    internal static int Limit(int level) => 1+(level>=12 ? 3 : level>=7 ? 2 : level>=2 ? 1 : 0);
    internal static string Today() => CharStore.FatigueDay(DateTimeOffset.UtcNow);
    internal sealed record State(string Day="", int Passed=0, int Tries=0, bool Cleared=false, Guid Entry=default)
    {
        internal int Floor => Cleared ? Passed : Passed%100+1;
        internal uint Dungeon => (uint)(First+Floor-1);
        internal int Left => Cleared ? 0 : Math.Max(0,2-Tries);
        internal State? On(string day)
        {
            if (Passed is <0 or >100 || Tries is <0 or >2 || string.CompareOrdinal(Day,day)>0 ||
                (Cleared && (Passed==0 || Tries==0))) return null;
            return Day==day ? this : new(day,Passed);
        }
    }

    internal sealed record Page(State Role, int Used, int Cap)
    {
        internal bool Allowed => Role.Left>0 && (Role.Tries>0 || Used<Cap);
        internal byte[] Account => [0,0,(byte)Math.Max(0,Cap-Used),(byte)Cap];
        internal byte[] Clear => [52,(byte)(Role.Cleared?1:0)];
        internal byte[] Selector()
        {
            // N27 with empty variable-length lists. Index 43 is the second tower's U16.
            var b=new byte[47];
            BitConverter.GetBytes((ushort)Role.Floor).CopyTo(b,43);
            return b;
        }
    }

    internal sealed class Run(CharRow row,State entry)
    {
        internal readonly State Start=entry;
        internal readonly int Character=row.Id;
        internal readonly string Account=row.AccountId;
        internal uint Map => Start.Dungeon-First+100247;
        internal SirocoQuestChain.Layout Route => new(0,Start.Dungeon,Map,Map,0,[new(Map,0,0,false)],0);
        internal bool Matches(GameSession s) => s.Grief==this && s.SpecialRunKind==0 &&
            s.Selected?.Id==Character && s.Selected.AccountId==Account && s.Account==Account &&
            s.PartyId==0 && s.DungeonId==Start.Dungeon && s.MapId==Map &&
            s.ActiveDungeonRoute is { Quest:0 } route && route.Dungeon==Start.Dungeon &&
            route.Boss==Map && !s.PlayerDead;
        internal bool Won(GameSession s) => Matches(s) && Packets.TrialCount(Map)>0 &&
            GameServer.TrialCleared(s,Map);

        // CN100 itemdropinfo_togclearreward.etc, independent rolls for each
        // named slot. Alternatives within one slot share a single draw.
        private readonly Lazy<(uint Item,uint Count)[]> prizes=new(()=>Draw(entry.Floor));
        internal (uint Item,uint Count)[] Prizes => prizes.Value;
        internal IReadOnlyDictionary<int,(uint Item,uint Count)[]> Display =>
            new Dictionary<int,(uint Item,uint Count)[]>{[0]=Prizes};
    }

    internal static (uint Item,uint Count)[] Draw(int floor)
    {
        bool special=floor is 50 or 100;
        uint pieces=0;
        var rewards=new List<(uint,uint)>();
        int last=special?9:10;
        for(int card=3;card<=last;card++)
        {
            int draw=Random.Shared.Next(10000),rate=card==10 ? 2800 : 2850;
            if(draw<rate) ++pieces;
            else if(card==last && draw<rate+500) rewards.Add((10303266,1));
        }
        if(pieces>0) rewards.Add((10160931,pieces));
        if(special) rewards.Add((10160930,1));
        return rewards.ToArray();
    }
}

public static partial class Packets
{
    private static void LoadGriefRooms(Dictionary<uint,TrialRoom> map)
    {
        uint[][] opponents=
        [
            [470],[55415],[10429],[15436],[20459],[60402],[5445],[25431],[65405],[471],
            [40408],[30438],[55401],[20465],[40405],[10441],[5438],[55414],[5435],[469],
            [35405],[10437],[465],[20457],[15433],[55407],[5433],[60401],[5441],[15425],
            [20455],[25426],[30434],[55410],[20466],[15421],[55402],[5436],[10439],[40416],
            [65401],[10435],[5444],[478],[10427],[20453],[55409],[5440],[10428],[15426],
            [25430],[15434],[40404],[30439],[20454],[5432],[468],[55403],[40407],[10440],
            [15427],[65406],[35406],[15430],[472],[15435],[5443],[464],[15422],[25419],
            [15423],[473],[25427],[30440],[476],[20458],[55411],[5437],[55406],[40409],
            [15431],[35401],[466],[25422],[40415],[55413],[5439],[40403],[40411],[20461],
            [15429],[10436],[65402],[477],[30446],[55405],[5431,5434,5434,5434,5434,5434,5434,5434,5434,5434,5434,5434,5434],[25418],[40419],[60405],
        ];
        for(int i=0;i<opponents.Length;i++)
        {
            uint id=100247u+(uint)i;
            var actors=new List<long[]>();
            var enemies=new List<int>();
            var indexes=new Dictionary<int,uint>();
            int actor=402;
            if(i==65)
                for(uint j=0;j<6;j++){
                    indexes.Add(actor,j);
                    actors.Add([actor++,1,1,0,0,255]);
                }
            for(int j=0;j<opponents[i].Length;j++)
            {
                indexes.Add(actor,(uint)j);
                enemies.Add(actor);
                actors.Add([actor++,opponents[i][j],90,5,0,255]);
            }
            map.Add(id,new(id,0,0,actors.ToArray(),enemies.ToArray(),Indexes:indexes));
        }
    }
}
