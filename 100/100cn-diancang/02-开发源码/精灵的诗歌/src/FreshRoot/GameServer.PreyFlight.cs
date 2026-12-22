#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task PublishFlightAsync(GameSession s,bool force=false)
    {
        if (s.SpecialRunKind!=9 || s.Prey is not {Admission.Paid:>0} run || !CurrentPlayer(s) ||
            s.Selected is not {} row || !run.Admission.Members.Contains((row.Id,row.AccountId))) return;
        await run.FlightDelivery.WaitAsync();
        try
        {
            if (s.Prey!=run || s.Selected?.Id!=row.Id || run.Finished) return;
            var now=DateTimeOffset.UtcNow;
            var jewel=RaidBenefit(s,flight:true);
            var view=run.ReadFlight(now,jewel is {Set:28,Buff:1383},force,out bool state,out bool delay);
            if (view==null) return;
            if (!view.Failed && view.Max==15000 && jewel is {Set:28,Buff:1383})
                _appliedRaidJewels.GetValue(run.Admission,_=>new(jewel.Leader,jewel.Account,jewel.Set,jewel.Revision));
            var symbols=view.Symbols(run.Path==PreyRun.Route.Guide);
            foreach (var member in run.Admission.Members)
            {
                if (!_online.TryGetValue(member.Id,out var target) || target.GamePort!=s.GamePort ||
                    target.Account!=member.Owner || target.SpecialRunKind!=9 || target.Prey!=run ||
                    !CurrentPlayer(target)) continue;
                if (state) await SendToSessionAsync(target,0,574,view.State,"prey-phase574");
                await SendToSessionAsync(target,0,570,symbols,"prey-flight570");
                if (delay) await SendToSessionAsync(target,0,583,view.DelayTimer(now),"prey-flight583");
            }
        }
        finally {run.FlightDelivery.Release();}
    }
}
