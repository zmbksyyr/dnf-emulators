#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115SpecEvents
{
    // ACT510 has no ordinary-dungeon producer: use only the authoritative heroes terminal.
    // ServerComposition supplies the pinned, locally projected calendar and live fame source.
    internal Func<CharacterRecord,uint>? JudgmentFame { get; set; }
    private static bool IsJudgmentSpec(PvfSpecEventScript script) => script.Event==PvfSpecEventScripts.Michaela;
    private static void ValidateJudgmentScript(PvfSpecEventScript script)
    {
        var specs=script.Specs.OrderBy(s=>s.Id).ToArray();
        if (!IsJudgmentSpec(script) || script.Window!=PvfSpecWindow.Dpl || script.LevelLimit!=115 || string.IsNullOrWhiteSpace(script.Edition) ||
            specs.Length!=3 || specs.Any(x=>x.Mission!="raid clear" || x.RaidCheckPairs is not [[15,4]] || x.Loops!=1 || x.DailyLimit!=0 || x.Conditions.Length!=0) ||
            specs[0] is not {Id:0,Character:false,Goal:1,Reset:PvfSpecReset.Weekly,WeeklyDay:4,Items:[{Item:490043840,Count:1}]} ||
            specs[1] is not {Id:1,Character:false,Goal:3,Reset:PvfSpecReset.Weekly,WeeklyDay:4,Items:[{Item:10424500,Count:400}]} ||
            specs[2] is not {Id:2,Character:true,Goal:1,Reset:PvfSpecReset.None,Items:[{Item:490043844,Count:1}]})
            throw new InvalidDataException("Michaela event differs from the 56.2.17.0 terminal rules");
    }

    internal SpecialDungeonActivityGrant[] JudgmentGrants(ModernRaidRun run, SpecialDungeonOwner[] cleared,
        Func<long,long,CharacterRecord?> find,DateTimeOffset at)
    {
        if (!run.IsJudgment || run.PhaseIndex!=0 || run.State!=ModernRaidRun.RunState.Result || !run.RuntimePhase.Cleared ||
            run.RuntimePhase.Capture().Judgment is not {Preset:30,Arrival:0,CompletedAt:>0} || run.FrozenReward.Length==0 || run.RewardDraw.Length==0)
            throw new InvalidDataException("Michaela event requires a frozen terminal settlement");
        long unix=at.ToUnixTimeSeconds();
        var script=ActiveInPeriod(unix).SingleOrDefault(IsJudgmentSpec);
        if(script==null) return [];
        ValidateJudgmentScript(script);
        var grants=new List<SpecialDungeonActivityGrant>();
        foreach (var group in cleared.OrderBy(o=>o.Character).GroupBy(o=>o.Account))
        {
            var people=new List<CharacterRecord>();
            foreach(var owner in group)
            {
                if(!run.Members.Any(m=>m.Account==owner.Account && m.Character==owner.Character) || !run.RewardEligible(owner.Character) || run.Clears(owner.Character,0)!=2)
                    throw new InvalidDataException("Unexpected Judgment event owner");
                var person=find(owner.Account,owner.Character) ?? throw new InvalidDataException("Missing Judgment character");
                if(person.AccountId!=owner.Account || person.Id!=owner.Character || JudgmentFame==null) throw new InvalidDataException("Judgment owner unavailable");
                // [SERVER_POLICY] Only the general [fame value] is an eligibility gate; goal-fame labels are not extra difficulties.
                if(person.Level>=script.LevelLimit && JudgmentFame(person)>=98455) people.Add(person);
            }
            if(people.Count==0) continue;
            string key=FormattableString.Invariant($"raid:15:4:{run.Id:N}:{group.Key}");
            string source=FormattableString.Invariant($"{script.Edition}:{run.RulesHash}:{key}:{string.Join(',',people.Select(c=>c.Id))}");
            string fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
            var grant=new ActivityStateGrant(script.Event,script.Edition,raw=>
            {
                var state=raw==null ? new State() : JsonSerializer.Deserialize<State>(raw,Json) ?? throw new InvalidDataException("Invalid ACT510 state");
                Advance(script,state,people[0],"raid clear",[15,4],unix,false);
                foreach(var person in people) Advance(script,state,person,"raid clear",[15,4],unix,true);
                return JsonSerializer.Serialize(state,Json);
            },key,fingerprint){RequireMatchingEdition=true};
            grants.Add(new(new(group.Key,people[0].Id),grant));
        }
        return grants.ToArray();
    }

    internal async Task SendJudgmentProgressAsync(GameConnectionState c,CharacterRecord character,CancellationToken ct)
    {
        var script=ActiveInPeriod(Now).SingleOrDefault(IsJudgmentSpec);
        if(script==null) return;
        ValidateJudgmentScript(script);
        var state=Load(character.AccountId,script).State;
        await SendListsAsync(c,character,script,state,true,ct);
        await SendListsAsync(c,character,script,state,false,ct);
    }
}
