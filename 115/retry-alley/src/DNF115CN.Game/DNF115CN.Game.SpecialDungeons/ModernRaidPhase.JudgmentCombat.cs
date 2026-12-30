#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidPhase
{
    // [SERVER_POLICY] In local Judgment the existing object-damage total is cumulative in static HP units.
    // Every authored lock must be reached in its own committed report. HP zero alone is not a death.
    internal bool ReportJudgmentDamage(PvfMichaelaJudgment.Actor target, long total)
    {
        if (rules.Judgment is not {} data || judgment is not {DefeatedAt:0} saved ||
            total<=0 || total>target.Hp || total<saved.Damage || Cleared || Failed) return false;
        int stage=target==data.Apostle ? 1 : target==data.Truth ? 2 : 0;
        if (stage==0 || saved.Preset!=stage*10 || Symbol("phase")!=stage || Symbol("ui phase")!=stage) return false;
        if (total==saved.Damage) return true;
        int remaining=target.Hp-(int)total;
        if (saved.Locks<target.Locks.Length && remaining<target.Locks[saved.Locks]) return false;
        int locks=saved.Locks+(saved.Locks<target.Locks.Length && remaining==target.Locks[saved.Locks] ? 1 : 0);
        judgment=saved with {Damage=(int)total,Locks=locks};
        SetSymbol(target.Type+" hp",remaining);
        if(stage==2) RefreshJudgmentConverge(data,judgment);
        Drain();
        return true;
    }

    internal void ReleaseJudgmentDamage()
    {
        if (rules.Judgment is not {} data || judgment is not {Preset:10 or 20,DefeatedAt:0} saved) return;
        var actor=saved.Preset==10 ? data.Apostle : data.Truth;
        judgment=saved with {Damage=0,Locks=0};
        SetSymbol(actor.Type+" hp",actor.Hp);
        if(saved.Preset==20 && !Failed)
        {
            SetSymbol("raid fail gauge",Math.Max(0,Symbol("raid fail gauge")-data.Terminal.Retreat));
            RefreshJudgmentConverge(data,judgment);
        }
        Drain();
    }

    internal bool DefeatJudgmentApostle()
    {
        if (rules.Judgment is not {} d || judgment is not {Preset:10} state || state.Damage!=d.Apostle.Hp ||
            state.Locks!=d.Apostle.Locks.Length || JudgmentHp(d.Apostle.Index)!=0 || Cleared || Failed ||
            dungeonStates[d.Apostle.Dungeon]!="open" || Symbol("phase transition")!=0 || !ClearOwnedDungeon(d.Apostle.Dungeon)) return false;
        SetSymbol("phase transition",1);
        Drain();
        if (judgment.Preset!=0 || !timers.ContainsKey((4,1)) || worldMonsters.Count!=0 || Symbol("ui phase")!=2)
            throw new InvalidDataException("Judgment transition rule did not complete");
        return true;
    }

    private bool ExecuteJudgmentTransition(PvfSection action, PvfMichaelaJudgment data)
    {
        if (judgment is not {} saved || Symbol("ui phase")!=2 || Symbol("phase transition")!=1) return false;
        var a=data.Apostle;var b=data.Truth;
        if (Symbol("phase")==1)
        {
            switch (action.Name)
            {
                case "remove object" when action.Values.Count==1:
                    string id=MichaelaLabel(action.Values[0].Text!);
                    if (id==a.Type && saved.Damage==a.Hp && RemoveWorldMonster(a.Location)) objects[a.Symbol]="removed";
                    else if (id==data.Inner.Type && objects.GetValueOrDefault(a.Symbol)=="removed") objects[data.Inner.Symbol]="removed";
                    else throw new InvalidDataException("Unexpected Judgment removal");
                    Revision++; return true;
                case "remove objects":
                    // The shared script also lists inactive normal-mode angels; they must not exist in preset 10.
                    if (worldMonsters.Count!=0 || action.Values.Any(v=>v.Text==null || objects.GetValueOrDefault(MichaelaLabel(v.Text))=="live"))
                        throw new InvalidDataException("Foreign actor in Judgment");
                    return true;
                case "move all party to location":
                    if (action.Integers is not [1] || worldMonsters.Count!=0 || objects.GetValueOrDefault(data.Inner.Symbol)!="removed")
                        throw new InvalidDataException("Invalid Judgment transition destination");
                    judgment=saved with {Preset=0,Damage=0,Locks=0};
                    effects.Add(new Effect(MichaelaMove,action.Values.ToArray()){AtMilliseconds=nowMilliseconds});
                    Revision++;return true;
            }
        }
        if (Symbol("phase")==2)
        {
            switch (action.Name)
            {
                case "summon objects by preset with location":
                    if (action.Integers is not [20] || saved.Preset!=0 || worldSerial!=1 || worldMonsters.Count!=0 || !SpawnWorldMonster(b.Location,b.Type))
                        throw new InvalidDataException("Invalid Judgment second preset");
                    judgment=saved with {Preset=20,TruthSince=nowMilliseconds};objects[b.Symbol]="normal";
                    SetDungeonState(b.Dungeon,"open");SetSymbol(b.Type+" hp",b.Hp);return true;
                case "start michaela converge":
                case "start michaela truth":
                    if (saved.Preset!=20 || action.Values.Count!=1 || MichaelaLabel(action.Values[0].Text!)!=b.Type)
                        throw new InvalidDataException("Invalid Judgment stage-2 owner");
                    if (action.Name=="start michaela truth")
                    {
                        SetSymbol("truth gauge",data.Terminal.Initial);
                        SetSymbol("max truth gauge",data.Terminal.Maximum);
                        SetSymbol("raid fail gauge",Math.Min(data.Terminal.Clamp,Symbol("raid fail gauge")));
                    }
                    else RefreshJudgmentConverge(data,saved);
                    return true;
            }
        }
        return false;
    }

    private void RestoreJudgmentTransition(JudgmentSetup saved, PvfMichaelaJudgment data, Effect[] moves)
    {
        var a=data.Apostle;var b=data.Truth;
        if ((saved.Preset!=30 && saved.Arrival!=1) || saved.Chains!=data.MaxChains || (saved.Preset!=20 && (saved.Damage!=0 || saved.Locks!=0)) ||
            Symbol("phase transition")!=1 || Symbol("ui phase")!=2 || dungeonStates[a.Dungeon]!="clear" ||
            objects.GetValueOrDefault(a.Type)!="dead" || objects.GetValueOrDefault(a.Symbol)!="removed" ||
            objects.GetValueOrDefault(data.Inner.Symbol)!="removed" || !symbols.TryGetValue(a.Type+" hp",out int hp) || hp!=0 ||
            Symbol("is exist "+a.Type)!=0 || moves.Length>1 || moves.Any(m=>m.Values.Length!=1 || m.Values[0].Bits!=1 || m.Values[0].Text!=null))
            throw new InvalidDataException("Invalid first Judgment clear");
        if (saved.Preset==0)
        {
            if (Symbol("phase")!=1 || worldMonsters.Count!=0 || worldSerial!=1 || dungeonStates[b.Dungeon]!="hide" ||
                (!Failed && (timers.Count!=1 || !timers.TryGetValue((4,1),out var timer) || timer.Due<nowMilliseconds || timer.Due>nowMilliseconds+1000 || timer.PausedAt!=null)))
                throw new InvalidDataException("Invalid Judgment intermission");
        }
        else RestoreJudgmentTerminal(saved,data);
        judgment=saved;
    }
}
