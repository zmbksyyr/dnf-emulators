using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Npgsql;

namespace FreshRoot;

internal sealed record AdventureTransfer(AdventureRun Run,long Deadline,bool Channel);

public sealed partial class GameSession
{
    internal AdventureTransfer ParkedAdventure;
}

public sealed partial class GameServer
{
    private readonly ConcurrentDictionary<(string Account,string Mac,string Ip),AdventureTransfer> _adventureHandoffs=new();

    private void ParkAdventureBattle(GameSession s)
    {
        if(s.AdventureBattle is not {} run)return;
        s.AdventureBattle=null;
        s.ParkedAdventure=null;
        if(!CurrentPlayer(s) || run.Account!=s.Account || run.Actor!=s.Selected.Id || run.Difficulty is not (0 or 1) ||
            run.GameDay!=AdventureLedger.Day(DateTimeOffset.UtcNow))return;
        s.ParkedAdventure=new(run,Environment.TickCount64+30_000,false);
    }

    // C3 reason 1. The old session loses ownership before publishing the ticket.
    private void RememberAdventureHandoff(GameSession s)
    {
        ParkAdventureBattle(s);
        var pending=s.ParkedAdventure;
        s.ParkedAdventure=null;
        string mac=AuthPending.NormalizeMac(s.Mac);
        if(!s.Authed || string.IsNullOrEmpty(s.Account) || mac.Length==0)return;
        long now=Environment.TickCount64;
        foreach(var entry in _adventureHandoffs)
            if(entry.Value.Deadline<=now)_adventureHandoffs.TryRemove(entry);
        var key=(s.Account,mac,s.RemoteAddress??"");
        if(pending==null || pending.Channel || pending.Run.Account!=s.Account || pending.Deadline<=now)
            _adventureHandoffs.TryRemove(key,out _);
        else _adventureHandoffs[key]=pending with{Channel=true};
    }

    // Only called after the normal C2/C4/C585 channel ticket has been consumed.
    private void TakeAdventureHandoff(GameSession s)
    {
        if(!s.Authed || !s.ChannelReconnect || string.IsNullOrEmpty(s.Account))return;
        var key=(s.Account,AuthPending.NormalizeMac(s.Mac),s.RemoteAddress??"");
        if(_adventureHandoffs.TryRemove(key,out var transfer) && transfer.Deadline>Environment.TickCount64)
            s.ParkedAdventure=transfer;
    }

    private void ResumeAdventureBattle(GameSession s)
    {
        var transfer=s.ParkedAdventure;
        s.ParkedAdventure=null;
        if(transfer==null || transfer.Deadline<=Environment.TickCount64 || s.AdventureBattle!=null || !CurrentPlayer(s))return;
        var run=transfer.Run;
        // A roster change within one connection can rebind the character. A
        // channel handoff must select the original character on first attempt.
        if(run.Account!=s.Account || (transfer.Channel && run.Actor!=s.Selected.Id) ||
            run.GameDay!=AdventureLedger.Day(DateTimeOffset.UtcNow))return;
        try
        {
            var check=_store.BeginAdventure(s.Selected,run.TeamRequest);
            if(check==null || check.Region!=run.Region || check.Dungeon!=run.Dungeon || check.Difficulty!=run.Difficulty ||
                check.Normal!=run.Normal || check.Hard!=run.Hard)return;
            s.AdventureBattle=run with {Actor=s.Selected.Id};
        }
        catch(Exception e) when(e is IOException or JsonException or InvalidDataException or NpgsqlException)
        {
            _log.Write($"DIAG adventure-resume char={s.Selected.Id} deferred={e.GetType().Name}");
        }
    }
}
