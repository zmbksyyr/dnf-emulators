using Serve100.Game;
using Serve100.Protocol;
using P = Serve100.Protocol.LocalGuildPackets;
using Rules = Serve100.Game.LocalGuildHongbaoRules;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    private byte[] HongbaoCount(LocalGuild guild,string account)
        =>P.HongbaoCount(guild.Hongbaos.Count(h=>h.Claimable(account,Now)),Rules.TakenToday(_registry.Guilds,account,_clock.GetUtcNow()));

    private async ValueTask<string> HongbaoAsync(P.Request r,WirePacket packet,RouteContext context,LocalGuildCharacter self,
        List<Func<ValueTask>> after,CancellationToken token)
    {
        var guild=_registry.Of(self.Id);
        var now=_clock.GetUtcNow();
        switch(r.Opcode)
        {
            case P.HongbaoListOpcode:
            {
                if(guild is null){await Ack(context,packet,P.HongbaoFail(P.ErrorGeneric),token);return "hongbao list: not member";}
                var rows=guild.Hongbaos.OrderByDescending(h=>h.Id)
                    .Select(h=>new P.HongbaoRow(h.Id,h.Item,h.Sender,(byte)h.Remaining,!h.Claimable(self.Account,Now),(uint)h.ExpiresAt)).ToArray();
                uint spent=Rules.SpentToday(context.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!,now);
                await Ack(context,packet,P.HongbaoList((ushort)guild.Members.Count,spent,(uint)Rules.TakenToday(_registry.Guilds,self.Account,now),rows),token);
                return $"hongbao list guild={guild.Id} rows={rows.Length}";
            }
            case P.HongbaoHistoryOpcode:
            {
                var hongbao=guild?.Hongbaos.FirstOrDefault(h=>h.Id==r.Value);
                await Ack(context,packet,hongbao is null?P.HongbaoFail(P.ErrorGeneric)
                    :P.HongbaoHistory(hongbao.Takers.Select(t=>(t.Name,t.Amount)).ToArray()),token);
                return $"hongbao history id={r.Value} rows={hongbao?.Takers.Count}";
            }
            case P.HongbaoGiveOpcode:
            {
                if(guild is null){await Ack(context,packet,P.HongbaoGiven(P.ErrorGeneric,r.Value,0),token);return "hongbao give: not member";}
                if(!Rules.IsItem(r.Value)||r.Byte0 is <Rules.MinShares or >Rules.MaxShares)
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return $"hongbao give rejected item={r.Value} shares={r.Byte0}";}
                if(Rules.Full(guild,Now)){await Ack(context,packet,P.HongbaoGiven(P.HongbaoListFull,r.Value,0),token);return "hongbao give: list full";}
                var fee=(LocalGuildFeeOutcome)(await context.Session.SubmitAsync(new LocalGuildFeeCommand(0,0){Item=r.Value},token)).Outcome!;
                if(!fee.Paid){await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return $"hongbao give: no item {r.Value}";}
                var given=Rules.Give(guild,self.Name,r.Value,r.Byte0,Now);
                Commit();
                await Notice(context,13,LocalAssetsModule.BagPacket(fee.Assets),token);
                await Ack(context,packet,P.HongbaoGiven(0,r.Value,given.Id),token);
                var counts=guild.Members.Select(m=>(m.Id,Body:HongbaoCount(guild,m.Account))).ToArray();
                after.Add(async()=>
                {
                    if(_world is null)return;
                    foreach(var (actor,body) in counts)await _world.SendToActorAsync(actor,0,P.HongbaoCountNoticeOpcode,body,token);
                });
                return $"hongbao given guild={guild.Id} id={given.Id} item={r.Value} shares={r.Byte0} total={given.Total}";
            }
            default:
            {
                var hongbao=guild?.Hongbaos.FirstOrDefault(h=>h.Id==r.Value);
                if(hongbao is null||hongbao.Takers.Any(t=>t.Account==self.Account)||Rules.TakenToday(_registry.Guilds,self.Account,now)>=Rules.DailyTakes)
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return $"hongbao take rejected id={r.Value}";}
                if(!hongbao.Live(Now)){await Ack(context,packet,P.HongbaoTaken(1,0),token);return $"hongbao take: {r.Value} is finished";}
                // 先存领取记录再加点券：中途出错只会少发，不会重复发。
                uint amount=Rules.Take(hongbao,self.Account,self.Name,Now);
                Commit();
                var paid=(LocalGuildFeeOutcome)(await context.Session.SubmitAsync(new LocalGuildFeeCommand(0,0){Cera=amount},token)).Outcome!;
                await Notice(context,53,LocalEntryPackets.AccountWallet(paid.Assets.Cera,paid.Assets.EventCera),token);
                await Ack(context,packet,P.HongbaoTaken(0,amount),token);
                return $"hongbao taken guild={guild!.Id} id={hongbao.Id} cera={amount}";
            }
        }
    }
}
