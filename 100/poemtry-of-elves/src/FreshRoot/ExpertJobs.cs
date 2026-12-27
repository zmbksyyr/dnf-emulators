using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// PVF n_Quest/Expertjob. [job change quest] 20 is a profession chain.
public static class ExpertJobs
{
    public static readonly (uint Id,int Item,int Count)[] Collections = {
        (2702,3037,100), (2708,3037,100), (2710,3037,100), (2712,3037,100),
        (11019,3227,1), (11014,2610024,1), (11017,2610042,1)
    };

    public static int Branch(uint id) => id switch {
        2702 or 11007 or 11019 or 11009 => 1,
        2708 or 11013 or 11014 or 11015 => 2,
        2710 or 10020 or 10021 => 3,
        2712 or 11016 or 11017 or 11018 => 4,
        _ => 0
    };

    public static int StartType(uint id) => id is 2702 or 2708 or 2710 or 2712 ? Branch(id) : 0;

    public static bool Eligible(CharRow row, uint id, uint[] previous)
    {
        int branch = Branch(id);
        if (row.Level < 20 || branch == 0) return false;
        var done = CharStore.GetCompletedQuests(row);
        if (done.Contains(id) || !previous.All(done.Contains)) return false;
        int current = JsonNode.Parse(row.StateJson)?["expert_job_type"]?.GetValue<int>() ?? 0;
        if (current != (StartType(id) != 0 ? 0 : branch)) return false;
        return !done.Concat(CharStore.GetAcceptedQuests(row)).Any(q => Branch(q) != 0 && Branch(q) != branch);
    }

    public static string Assign(string json, uint quest)
    {
        int type = StartType(quest);
        var state = JsonNode.Parse(json)!.AsObject();
        if (type == 0 || (state["expert_job_type"]?.GetValue<int>() ?? 0) != 0)
            throw new InvalidOperationException("Invalid expert job assignment");
        state["expert_job_type"] = type;
        state["expert_job_level"] = 1;
        state["expert_job_exp"] = 0;
        state["expert_job_durability"] = type is 1 or 3 ? 300 : 0;
        state["expert_recipes"]=System.Text.Json.JsonSerializer.SerializeToNode(Professions.Learned(state));
        return state.ToJsonString();
    }

    public const uint DisassemblyLesson = 10021;

    public static int Type(CharRow row) => JsonNode.Parse(row.StateJson)?["expert_job_type"]?.GetValue<int>() ?? 0;

    // Mode 0 reader 336ABD1 / 3367141 -> 3365B90: U8 profession + U32 experience.
    // Fill the fixed templates before inserting name, aura and pet data.
    public static void FillSummary(byte[] packet,CharRow row)
    {
        // Fixed scene records through pet, flag and value; a second empty
        // length-prefixed string (3365EE6), U32, U16, U32 and three flags.
        const int at=161 + 14*25 + 49 + 4 + 4 + 2 + 4 + 3;
        if(packet.Length!=637 || BitConverter.ToInt32(packet,147)!=4 || packet[160]!=14)
            throw new System.IO.InvalidDataException("Unexpected character summary");
        var state=JsonNode.Parse(row.StateJson);
        packet[at]=state?["expert_job_type"]?.GetValue<byte>()??0;
        BitConverter.TryWriteBytes(packet.AsSpan(at+1),state?["expert_job_exp"]?.GetValue<uint>()??0);
    }

    // Older disassemblers have only the profession rank. An explicitly
    // upgraded machine keeps its own rank and repair price.
    internal static int MachineLevel(JsonObject state) => Math.Clamp(
        state["expert_machine_level"]?.GetValue<int>() ??
        (state["expert_job_type"]?.GetValue<int>()==3 ? state["expert_job_level"]?.GetValue<int>() : null) ?? 1,1,11);

    internal static byte[] EnchantGrades(JsonObject state)
    {
        var recipes=Professions.Catalog.Value.Recipes;
        int level=state["expert_job_level"]?.GetValue<int>()??1;
        return Professions.Learned(state).Where(id=>recipes.TryGetValue(id,out var r) &&
            r.Job==1 && r.Level<=level && r.Output.Length==0 && r.Grade is >=0 and <=6)
            .Select(id=>(byte)recipes[id].Grade).Distinct().Order().ToArray();
    }

    // N205 (3089D70) carries give-up count, type and job-specific data.
    public static byte[] Info(CharRow row)
    {
        var state=JsonNode.Parse(row.StateJson)!.AsObject();
        byte job=state["expert_job_type"]?.GetValue<byte>()??0;
        var data=new System.Collections.Generic.List<byte>{state["expert_giveups"]?.GetValue<byte>()??0,job};
        if(job is 1 or 2 or 4)
        {
            var rules=Professions.Catalog.Value.Recipes;
            var ids=Professions.Learned(state).Where(id=>rules.TryGetValue(id,out var r)&&r.Job==job)
                .OrderBy(id=>id).Take(byte.MaxValue).ToArray();
            data.Add((byte)ids.Length);
            foreach(int id in ids)Wire.PutU32(data,(uint)id);
            if(job==1){
                var grades=EnchantGrades(state);
                data.Add((byte)grades.Length);
                data.AddRange(grades);
            }
        }
        if(job is 1 or 3)
        {
            Wire.PutU32(data,(uint)(job==3?MachineLevel(state):Math.Clamp(state["expert_job_level"]?.GetValue<int>()??1,1,11)));
            Wire.PutU32(data,state["expert_job_durability"]?.GetValue<uint>()??0);
        }
        return data.ToArray();
    }
}
