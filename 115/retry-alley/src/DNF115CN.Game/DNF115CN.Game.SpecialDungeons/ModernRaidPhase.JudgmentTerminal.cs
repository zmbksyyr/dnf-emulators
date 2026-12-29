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
    // [SERVER_POLICY] Stage 2 uses elapsed script time, not packet count. The authored skip
    // thresholds end the local converge sequence, but never grant damage, victory or loot.
    private static int TruthAt(PvfMichaelaJudgment.TruthRules cfg,long elapsed) =>
        (int)Math.Min(cfg.Maximum,cfg.Initial+elapsed/1000*cfg.PerSecond);

    private static int ConvergeAt(PvfMichaelaJudgment data, JudgmentSetup state,long elapsed)
    {
        var cfg=data.Terminal;
        if(data.Truth.Hp-state.Damage<=cfg.SkipHp || TruthAt(cfg,elapsed)>=cfg.SkipGauge) return cfg.Converge.Length;
        long seconds=elapsed/1000;
        for(int i=0;i<cfg.Converge.Length;i++)
        {
            seconds-=cfg.Converge[i];
            if(seconds<0) return i;
        }
        return cfg.Converge.Length;
    }

    private void RefreshJudgmentConverge(PvfMichaelaJudgment data, JudgmentSetup state) =>
        SetSymbol("michaela converge progress",ConvergeAt(data,state,nowMilliseconds-state.TruthSince));

    private void AdvanceJudgmentClock(long previous)
    {
        if(Cleared || Failed || rules.Judgment is not {} data || judgment is not {Preset:20,FrozenAt:0} saved) return;
        var cfg=data.Terminal;
        long elapsed=nowMilliseconds-saved.TruthSince;
        SetSymbol("truth gauge",TruthAt(cfg,elapsed));
        RefreshJudgmentConverge(data,saved);
        // [SERVER_POLICY] Apply the authored linear rate per second. Absolute offsets preserve
        // fractions over short ticks, including across a restart or a change of party instance.
        long rate=Symbol("raid fail linear rate");
        long decay=checked(elapsed*rate/1000-(previous-saved.TruthSince)*rate/1000);
        if(decay>0) SetSymbol("raid fail gauge",(int)Math.Max(0,Symbol("raid fail gauge")-decay));
        Drain();
    }

    internal bool DefeatJudgmentTruth()
    {
        if (Cleared || Failed || rules.Judgment is not {} data || judgment is not {Preset:20,DefeatedAt:0} saved ||
            saved.Damage!=data.Truth.Hp || saved.Locks!=data.Truth.Locks.Length || JudgmentHp(data.Truth.Index)!=0 ||
            WorldGeneration(data.Truth.Location)!=2 || Symbol("phase")!=2 || Symbol("fail guard flag")!=0 ||
            Symbol("raid fail gauge")<=0 || Symbol("michaela converge progress")!=data.Terminal.Converge.Length ||
            dungeonStates[data.Truth.Dungeon]!="open" || objects.GetValueOrDefault(data.Truth.Symbol)!="normal" || timers.Count!=0 ||
            !ClearOwnedDungeon(data.Truth.Dungeon)) return false;
        var pending=data.Terminal.Removal;
        judgment=saved with {DefeatedAt=nowMilliseconds};
        objects[data.Truth.Symbol]="pending";
        SetTimer(pending.Kind,pending.Key,checked(nowMilliseconds+pending.Seconds*1000L));
        Revision++;
        return true;
    }

    private bool FinishJudgmentRemoval((int,int) id)
    {
        if (rules.Judgment is not {} data || id!=(data.Terminal.Removal.Kind,data.Terminal.Removal.Key)) return false;
        if (judgment is not {Preset:20,DefeatedAt:>0,FrozenAt:0} saved ||
            saved.DefeatedAt+data.Terminal.Removal.Seconds*1000L!=nowMilliseconds || JudgmentHp(data.Truth.Index)!=0 ||
            objects.GetValueOrDefault(data.Truth.Symbol)!="pending" || !RemoveWorldMonster(data.Truth.Location))
            throw new InvalidDataException("Invalid Judgment pending removal");
        objects[data.Truth.Symbol]="removed";
        Dispatch(new Event("on change symbol",0,0,data.Truth.Symbol));
        if(judgment is not {Preset:30,Arrival:300} || judgment.FrozenAt!=nowMilliseconds || Symbol("phase")!=3 ||
            !timers.TryGetValue((data.Terminal.Show.Kind,data.Terminal.Show.Key),out var show) ||
            show.Due!=nowMilliseconds+data.Terminal.Show.Seconds*1000L)
            throw new InvalidDataException("Missing authored Judgment last show");
        return true;
    }

    private bool ExecuteJudgmentTerminal(PvfSection action,PvfMichaelaJudgment data)
    {
        if (judgment is not {DefeatedAt:>0} saved || Symbol("phase transition")!=1 || Failed || Cleared) return false;
        switch(action.Name)
        {
            case "remove all objects":
                if(worldMonsters.Count!=0 || worldGenerations.Count!=0 || objects.GetValueOrDefault(data.Truth.Symbol)!="removed" ||
                    Symbol("fail guard flag")!=1 || Symbol("raid fail linear rate")!=0) throw new InvalidDataException("Judgment actors remain");
                return true;
            case "snapshot raid result":
                if(saved.FrozenAt!=0 || Symbol("phase")!=2 || Symbol("fail guard flag")!=1 || worldMonsters.Count!=0 ||
                    dungeonStates[data.Truth.Dungeon]!="clear" || saved.DefeatedAt+1000L*data.Terminal.Removal.Seconds!=nowMilliseconds)
                    throw new InvalidDataException("Invalid Judgment result freeze");
                judgment=saved with {FrozenAt=nowMilliseconds};Revision++;return true;
            case "summon objects by preset with location" when Symbol("phase")==3:
                if(action.Integers is not [30] || saved.Preset!=20 || saved.FrozenAt!=nowMilliseconds || worldSerial!=2 || worldMonsters.Count!=0)
                    throw new InvalidDataException("Invalid Judgment virtual preset");
                // 801 is a scripted presentation. Do not create a third combat generation.
                objects[data.LastShow.Symbol]="normal";
                judgment=saved with {Preset=30,Damage=0,Locks=0};Revision++;return true;
            case "move all party to location" when Symbol("phase")==3:
                if(saved.Preset!=30 || action.Integers is not [int destination] ||
                   !(destination==data.LastShow.Location && saved.Arrival==1 && nowMilliseconds==saved.FrozenAt ||
                     destination==0 && saved.Arrival==data.LastShow.Location && nowMilliseconds==saved.FrozenAt+data.Terminal.Show.Seconds*1000L))
                    throw new InvalidDataException("Invalid Judgment virtual movement");
                judgment=saved with {Arrival=destination};Revision++;return true;
            case "clear phase":
                if(saved.Preset!=30 || saved.Arrival!=0 || saved.CompletedAt!=0 || Symbol("phase")!=3 || Symbol("fail guard flag")!=1 ||
                   timers.Count!=0 || nowMilliseconds!=saved.FrozenAt+data.Terminal.Show.Seconds*1000L || worldMonsters.Count!=0 ||
                   objects.GetValueOrDefault(data.LastShow.Symbol)!="normal" || !CompleteOwnedPhase())
                    throw new InvalidDataException("Unauthorized Judgment completion");
                objects[data.LastShow.Symbol]="removed";
                judgment=saved with {CompletedAt=nowMilliseconds};return true;
        }
        return false;
    }

    private void RestoreJudgmentTerminal(JudgmentSetup saved,PvfMichaelaJudgment data)
    {
        var b=data.Truth;var cfg=data.Terminal;
        bool killed=saved.DefeatedAt>0, show=saved.Preset==30;
        long end=show?saved.FrozenAt:nowMilliseconds;
        if (saved.TruthSince<=0 || saved.TruthSince>end || end>nowMilliseconds || worldSerial!=2 ||
            saved.DefeatedAt<0 || (killed && (saved.DefeatedAt<saved.TruthSince || saved.DefeatedAt>end)) ||
            Symbol("max truth gauge")!=cfg.Maximum || Symbol("truth gauge")!=TruthAt(cfg,end-saved.TruthSince) ||
            Symbol("raid fail gauge")<0 || Symbol("raid fail gauge")>cfg.Clamp || (!Failed && Symbol("raid fail gauge")==0) ||
            dungeonStates[b.Dungeon]!=(killed?"clear":"open") || !symbols.ContainsKey(b.Type+" hp"))
            throw new InvalidDataException("Invalid Judgment clock or boss state");
        bool ValidTimer(PvfMichaelaJudgment.Clock clock,long origin) => timers.Count==1 &&
            timers.TryGetValue((clock.Kind,clock.Key),out var t) && t.Due==origin+clock.Seconds*1000L &&
            t.Due>=nowMilliseconds && t.PausedAt==null && t.State==null && t.WorldGeneration==0;
        if(!show)
        {
            if (saved.Preset!=20 || saved.FrozenAt!=0 || saved.CompletedAt!=0 || Cleared || Symbol("phase")!=2 ||
                Symbol("fail guard flag")!=0 || Symbol("raid fail linear rate")!=10256 ||
                worldMonsters.Count!=1 || worldGenerations.Count!=1 || worldMonsters.GetValueOrDefault(b.Location)!=b.Type ||
                WorldGeneration(b.Location)!=2 || objects.GetValueOrDefault(b.Type)!="live" || Symbol("is exist "+b.Type)!=1 ||
                objects.GetValueOrDefault(b.Symbol)!=(killed?"pending":"normal") || saved.Damage<0 || saved.Damage>b.Hp ||
                saved.Locks!=b.Locks.Count(n=>n>=b.Hp-saved.Damage) || Symbol(b.Type+" hp")!=b.Hp-saved.Damage ||
                Symbol("michaela converge progress")!=ConvergeAt(data,saved,end-saved.TruthSince) ||
                (killed && saved.Damage!=b.Hp) || (killed && !Failed ? !ValidTimer(cfg.Removal,saved.DefeatedAt) : timers.Count!=0))
                throw new InvalidDataException("Invalid second Judgment encounter");
            return;
        }
        if(!killed || saved.FrozenAt!=saved.DefeatedAt+cfg.Removal.Seconds*1000L || Symbol("phase")!=3 ||
           Symbol("fail guard flag")!=1 || Symbol("raid fail linear rate")!=0 || Symbol("michaela converge progress")!=cfg.Converge.Length ||
           worldMonsters.Count!=0 || worldGenerations.Count!=0 || objects.GetValueOrDefault(b.Type)!="dead" || Symbol("is exist "+b.Type)!=0 ||
           Symbol(b.Type+" hp")!=0 || objects.GetValueOrDefault(b.Symbol)!="removed" || objects.GetValueOrDefault(data.LastShow.Symbol)!=(Cleared?"removed":"normal") ||
           (Cleared ? saved.CompletedAt!=saved.FrozenAt+cfg.Show.Seconds*1000L || saved.CompletedAt>nowMilliseconds || saved.Arrival!=0 || timers.Count!=0 :
            saved.CompletedAt!=0 || saved.Arrival!=data.LastShow.Location || (Failed ? timers.Count!=0 : !ValidTimer(cfg.Show,saved.FrozenAt))))
            throw new InvalidDataException("Invalid Judgment finale");
    }
}
