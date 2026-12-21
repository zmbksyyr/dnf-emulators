#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    // Ordinary raid only. Keep the previous completion in Cleared for
    // settlement. Reopening the route must never erase a participant's card.
    private const uint KhazanSupport=100000598;
    private readonly object _supportGate=new();
    private readonly HashSet<(int Character,long Entered)> _supportCredits=new();
    private long _supportReopens;
    private long _supportClear;
    private long _supportClearFloor;

    internal AntonTimer[] KhazanTimers(DateTimeOffset now)
    {
        if (!IsKhazanSupport(KhazanSupport) || Phase!=1 || InBreak || Failed || Finished || now>=ExpiresAt)
            return [];
        lock (_supportGate)
        {
            if (_supportClear==0 || now.UtcTicks>=_supportReopens) return [];
            var cleared=new DateTimeOffset(_supportClear,TimeSpan.Zero);
            var open=new AntonTimer(1,(int)KhazanSupport,cleared.AddSeconds(90).ToUnixTimeSeconds(),"");
            return NaturalKhazanRelease(now)
                ? [open,new AntonTimer(3,(int)KhazanSupport,cleared.AddSeconds(30).ToUnixTimeSeconds(),"")]
                : [open];
        }
    }

    internal bool IsKhazanSupport(uint id) =>
        id==KhazanSupport && Admission is {Paid:EntryCostItem,Paths:RaidPath.OzmaNormal};

    private bool CanRevisitKhazanSupport(uint id,DateTimeOffset now)
    {
        if (!IsKhazanSupport(id) || Phase!=1 || InBreak || Failed || Finished ||
            now>=ExpiresAt || !Unlocked.Contains(id)) return false;
        lock (_supportGate) return _supportReopens>0 && now.UtcTicks>=_supportReopens;
    }

    internal bool KhazanSupportCredited(GameSession s)
    {
        if (s.Selected is not {} row || s.Ozma!=this || !IsKhazanSupport(s.DungeonId) ||
            s.MapId!=100002177 || !s.KilledByMap.TryGetValue(s.MapId,out var dead) || !dead.Contains(402)) return false;
        lock (_supportGate) return _supportCredits.Contains((row.Id,s.DungeonEnteredAt.UtcTicks));
    }

    // One time window per actual support-map kill. A delayed C39 from an
    // earlier visit cannot open another window, even after the 90s timer.
    internal bool MarkKhazanSupport(GameSession s,DateTimeOffset now)
    {
        if (!IsKhazanSupport(s.DungeonId) || s.Ozma!=this || s.SpecialRunKind!=8 ||
            !s.SettlementStarted || s.SettlementPublished || s.Phase!="Dungeon" ||
            s.Selected is not {} row || row.AccountId!=s.Account ||
            !Admission.Members.Contains((row.Id,s.Account)) ||
            s.PartyId==0 || s.SpecialRunPartyId!=s.PartyId ||
            s.DungeonEnteredAt==default || s.DungeonEnteredAt>now ||
            s.MapId!=100002177 || SpecialDungeons.Find(KhazanSupport)?.Boss!=s.MapId ||
            !Packets.IsRoomBossActor(s.MapId,402) ||
            !Packets.TryGetRoomMonster(s.MapId,402,out uint code,out _,out _) || code!=109012545 ||
            !s.KilledByMap.TryGetValue(s.MapId,out var dead) || !dead.Contains(402)) return false;
        lock (_supportGate)
        {
            long entered=s.DungeonEnteredAt.UtcTicks;
            if (_supportCredits.Contains((row.Id,entered))) return false;
            if (_supportClear!=0 && entered<=_supportClear)
            {
                // Every paid member with their own actual defeat in the
                // same window can leave, even in a parallel party. Never
                // grant a second stage reward or extend the first timer.
                if (entered>=_supportClearFloor)
                    _supportCredits.Add((row.Id,entered));
                return false;
            }
            if (entered<_supportReopens || !CanEnter(KhazanSupport,now)) return false;
            Cleared.Add(KhazanSupport);
            _supportCredits.Add((row.Id,entered));
            _supportClearFloor=_supportReopens;
            _supportClear=now.UtcTicks;
            _supportReopens=now.AddSeconds(90).UtcTicks;
            NoteKhazanSupportClear(KhazanSupport,now);
            return true;
        }
    }
}
