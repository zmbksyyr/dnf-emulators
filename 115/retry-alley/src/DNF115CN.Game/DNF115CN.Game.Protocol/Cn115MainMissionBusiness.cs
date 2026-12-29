#nullable enable
using System;
using System.IO;
using System.Threading;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Consumes facts from successful server business operations.</summary>
public static class Cn115MainMissionBusiness
{
    public static void Record(GameConnectionState c,MainMissionSignal signal,IProtocolLog log,
        long? expectedAccount=null,long? expectedCharacter=null)
    {
        if(c.MainMissions is not {} missions || c.Session.State!=SessionState.CharacterSelected ||
            c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long character)return;
        // The initiating handler may have completed its transaction for an earlier selection.
        if((expectedAccount.HasValue && expectedAccount.Value!=account) ||
           (expectedCharacter.HasValue && expectedCharacter.Value!=character))return;
        long revision=c.Session.SelectionRevision;
        void Current()
        {
            c.Disconnected.ThrowIfCancellationRequested();
            if(c.Session.State!=SessionState.CharacterSelected || c.Session.SelectionRevision!=revision ||
                c.Session.AccountId!=account || c.Session.SelectedCharacterId!=character)
                throw new OperationCanceledException("Mission business owner changed");
        }
        try
        {
            var receipt=missions.Record(account,character,signal,Current);
            if(receipt.Applied)log.Write(ProtocolLogLevel.Info,"MAINMISSION",$"business kind={signal.Kind} changed={receipt.Changed} completed={receipt.Completed}",c.ConnectionId);
        }
        catch(OperationCanceledException)when(c.Disconnected.IsCancellationRequested || c.Session.SelectionRevision!=revision) { }
        catch(Exception ex)when(ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            // The source business transaction has already committed. Preserve its result and diagnose a failed mission projection.
            log.Write(ProtocolLogLevel.Warn,"MAINMISSION",$"business projection rejected kind={signal.Kind} error={ex.GetType().Name}",c.ConnectionId);
        }
    }

    public static void Fatigue(GameConnectionState c,string run,int room,int layer,OrdinaryRoomFatigueCharge charge,IProtocolLog log)
    {
        if(charge.Success && charge.Charged>0)
            Record(c,new($"fatigue:{run}:{room}:{layer}","use fatigue",charge.Charged),log);
    }

    // [SERVER_POLICY V5-MM-3] Proper level-100 content uses the authored minimum/basis level.
    // The official relative-level threshold remains unproven. Scripted non-combat actors are excluded by the caller.
    public static bool Proper(QuestAdventureProfile profile)=>Math.Max(profile.MinimumLevel,profile.BasisLevel)>=100;

    public static void Clear(GameConnectionState c,string run,QuestAdventureProfile profile,IProtocolLog log,byte? grade=null)
        =>Record(c,new($"dungeon-clear:{run}","dungeon clear",Dungeon:profile.Id,Difficulty:profile.Difficulty,
            Proper:Proper(profile)){ClearGrade=grade},log);
}