#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FreshRoot;

public sealed partial class CharStore
{
    // CN100 adventurersystem2018.etc [first weekly dungeon info config].
    private static readonly byte[] WeeklyDefaults = [27,26,19,22,24];
    private static Encoding WeeklyNameEncoding => Encoding.GetEncoding(54936);

    // The native display table has 28 indices. Five retired indices have no
    // display rule in this client. Empty positions use 0xff, not dungeon 0.
    private static bool WeeklyIndex(byte id) =>
        id is 0 or 1 or 4 or (>=6 and <=15) or 17 or (>=19 and <=27);

    private static bool ValidWeeklySelection(byte[] values)
    {
        if (values.Length!=5) return false;
        var seen=new HashSet<byte>();
        return values.All(id=>id==byte.MaxValue || (WeeklyIndex(id) && seen.Add(id)));
    }

    // C783 and N708 share the same five-byte layout. Never persist a read,
    // including the first visit to a character with no saved selection.
    internal byte[]? WeeklyDungeons(CharRow expected,byte[]? selection=null)
    {
        if (selection!=null && !ValidWeeklySelection(selection)) return null;
        var before=AdventureRead(expected.AccountId);
        var data=Ledger(before);
        if(selection==null)
            return (data.Weekly is {} saved && ValidWeeklySelection(saved) ? saved : WeeklyDefaults).ToArray();
        if(data.Weekly==null || !data.Weekly.SequenceEqual(selection))
        {
            data.Weekly=selection.ToArray();
            if(AdventureSave(expected,expected,before,data)==null)return null;
        }
        return selection.ToArray();
    }

    private CharRow[] WeeklyRoster(CharRow expected)
    {
        var account=ListCharacters(expected.AccountId).Where(c=>c.AccountId==expected.AccountId)
            .OrderBy(c=>c.Slot).ThenBy(c=>c.Id).ToArray();
        return account.Any(c=>c.Id==expected.Id) ? account : [];
    }

    private static bool PutWeeklyName(List<byte> output,string name)
    {
        var raw=WeeklyNameEncoding.GetBytes(name);
        if (raw.Length is <1 or >=30 || name.Contains('\0')) return false;
        Wire.PutU32(output,(uint)raw.Length);
        output.AddRange(raw);
        return true;
    }

    // C781 requests the account's character list for the selected region.
    // N705 also feeds the name list. Its weekly tab filters to Lv95+ itself.
    internal byte[]? WeeklyCharacters(CharRow expected,byte region)
    {
        var roster=WeeklyRoster(expected);
        if (roster.Length is 0 or >byte.MaxValue) return null;
        var output=new List<byte>{region,(byte)roster.Length};
        foreach (var member in roster)
        {
            if (!PutWeeklyName(output,member.Name)) return null;
            output.Add(member.Id==expected.Id ? (byte)1 : (byte)0);
            Wire.PutU16(output,(ushort)Math.Clamp(member.Level,1,100));
            output.Add((byte)member.Job);
            output.Add((byte)(GetGrowType(member)&15));
            output.Add((byte)((GetGrowType(member)>>4)&7));
            output.Add(0);
        }
        return output.ToArray();
    }

    // C782 has a region, a column (28 means initial fetch), up to fourteen
    // names and no account ID. Resolve only names from the current account.
    internal byte[]? WeeklyCounts(CharRow expected,byte[] body)
    {
        if (body.Length<3 || body[0]>1 || body[1]>28 || body[2] is 0 or >14) return null;
        var roster=WeeklyRoster(expected);
        if (roster.Length==0) return null;
        var now=DateTimeOffset.UtcNow;
        var output=new List<byte>{body[0],body[2]};
        var selected=new HashSet<int>();
        int offset=3;
        for (int i=0;i<body[2];i++)
        {
            if (body.Length-offset<4) return null;
            int length=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset));
            offset+=4;
            if (length is <1 or >=30 || body.Length-offset<length) return null;
            string name=WeeklyNameEncoding.GetString(body,offset,length);
            offset+=length;
            if (!WeeklyNameEncoding.GetBytes(name).AsSpan().SequenceEqual(body.AsSpan(offset-length,length))) return null;
            var member=roster.FirstOrDefault(c=>c.Name==name);
            if (member==null || !selected.Add(member.Id) || !PutWeeklyName(output,member.Name)) return null;
            output.AddRange(WeeklyRecord(member,now));
        }
        return offset==body.Length ? output.ToArray() : null;
    }

    // N706 has 28 used counts, 28 daily counts and 28 availability bytes.
    // The UI subtracts used counts from its own PVF caps. Daily-only special
    // rewards use the second array. Untracked content displays a dash. Using
    // -100 there would instead keep the native client requesting a refill.
    private byte[] WeeklyRecord(CharRow member,DateTimeOffset now)
    {
        var record=new byte[252];
        if (member.Level<95) return record;
        var counters=DisplayDungeonCounts(member,now);
        void Set(int column,int weekly,int daily)
        {

            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4*column),Math.Max(0,weekly));
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(112+4*column),Math.Max(0,daily));
            record[224+column]=1;
        }
        Set(0,counters.PreyWeekly,counters.PreyDaily);
        Set(1,counters.CosmoFiendWeekly,counters.CosmoFiendDaily);
        var hope=HopeSpent(member,now);
        Set(4,hope.Weekly,hope.Daily);
        Set(7,counters.FiendWeekly,counters.FiendDaily);
        var report=System.Text.Json.Nodes.JsonNode.Parse(member.StateJson)?[WeeklyReportKey] as System.Text.Json.Nodes.JsonObject;
        Set(8,report?["week"]?.GetValue<string>()==DungeonCountsWeek(now)?ReadCount(report,"guild"):0,0);
        for(int i=10;i<=13;i++)
            Set(i,0,report?["day"]?.GetValue<string>()==DungeonCountsDay(now)?ReadCount(report,$"chester{i}"):0);
        Set(9,counters.OculusWeekly,counters.OculusDaily);
        // Leave untracked columns unavailable instead of reporting zero uses.
        Set(14,0,counters.OculusAbyssRewardDaily);
        Set(15,counters.SiroccoRaidWeekly,counters.SiroccoRaidDaily);
        Set(17,counters.ExileWeekly,counters.ExileDaily);
        Set(19,counters.BlackCrowWeekly,counters.BlackCrowDaily);
        var challenge=GetSiroccoChallengeState(member,now);
        if(UnlimitedEntries)challenge=challenge with { Daily=0, Weekly=0 };
        Set(20,challenge.Weekly,challenge.Daily);
        Set(22,0,counters.BlackCrowDaily522);
        Set(23,0,counters.BlackCrowDaily523);
        Set(24,0,counters.BlackCrowDaily524);
        Set(25,0,counters.BlackCrowDaily525);
        Set(27,counters.OzmaWeekly,counters.OzmaDaily);
        return record;
    }
}
