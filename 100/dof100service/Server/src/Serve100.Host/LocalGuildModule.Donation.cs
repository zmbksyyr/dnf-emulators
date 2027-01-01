using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    private bool _donationRecovery=true;

    // 玩家库先提交，公会文件再保存余额和已应用总额。断电后只补差额，避免重放已花掉的资金。
    private async ValueTask RecoverDonationsAsync(CancellationToken token)
    {
        if(!_donationRecovery||DonationStore is null)return;
        var pending=new List<(LocalGuild Guild,long Total,uint Funds)>();
        foreach(var row in await DonationStore.ReadGuildDonationsAsync(token))
        {
            if(_registry.Find(row.Guild) is not {} guild||guild.CreatedAt!=row.Created||guild.DonationsApplied==row.Total)continue;
            long delta=checked(row.Total-guild.DonationsApplied);
            if(delta<=0||delta+guild.PublicFunds>LocalGuildHallRules.FundsLimit(guild.GuardianLevel))
                throw new InvalidDataException("Guild donation ledger disagrees with saved funds");
            pending.Add((guild,row.Total,checked(guild.PublicFunds+(uint)delta)));
        }
        foreach(var (guild,total,funds) in pending){guild.DonationsApplied=total;guild.PublicFunds=funds;}
        if(pending.Count!=0)Commit();
        _donationRecovery=false;
    }

    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> DonationRoutes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:LocalPartyWorldPackets.ChatOpcode}
                ?new(route.Key,new DonationHandler(this,route.Value)):route;
    }

    private sealed class DonationHandler(LocalGuildService service,IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket p)=>inner is not IBodyProbe probe||probe.Accepts(p);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            const string name="公会捐款";
            if(packet.Body.Length>=12&&packet.Body[0] is 0 or 2 or 3 or LocalPartyWorldPackets.GuildChatMode or LocalPartyWorldPackets.GuildChatLegacyMode)
            {
                string text;
                try{text=CodePagesEncodingProvider.Instance.GetEncoding(54936)!.GetString(LocalPartyWorldPackets.ReadChat(packet.Body).Text).Trim();}
                catch(ProtocolException){return inner.HandleAsync(packet,context,token);}
                if(text.StartsWith(name,StringComparison.Ordinal)&&(text.Length==name.Length||char.IsWhiteSpace(text[name.Length])))
                {
                    uint.TryParse(text.AsSpan(name.Length).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var amount);
                    return service.DonateAsync(context,packet.Sequence,amount,token);
                }
            }
            return inner.HandleAsync(packet,context,token);
        }
    }

    private sealed record DonationResult(string Message,LocalAssetsSnapshot? Assets=null,uint Guild=0);

    private async ValueTask<RouteResult> DonateAsync(RouteContext context,ushort sequence,uint amount,CancellationToken token)
    {
        DonationResult result;
        if(amount==0)result=new("请输入 公会捐款 金额，例如 公会捐款 10000。");
        else if(_world is not null&&await _world.InTradeAsync(context.Session,token))result=new("交易中无法捐款。");
        else
        {
            await _gate.WaitAsync(token);
            try{result=await DonateLockedAsync(context.Session,sequence,amount,token);}
            catch(GuildSaveException e)
            {
                _log.LogWarning(e,"GuildDonationRecoveryPending");
                result=new("公会账目正在恢复，请稍后查询。");
            }
            finally{_gate.Release();}
        }
        if(result.Assets is {} assets)await Notice(context,13,LocalAssetsModule.BagPacket(assets),token);
        await Notice(context,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(result.Message),token);
        if(result.Guild!=0)await PublishGuildAsync(result.Guild,0,token);
        return new(result.Assets is null?"GuildDonationRejected":"GuildDonation",result.Message);
    }

    private async ValueTask<DonationResult> DonateLockedAsync(GameSession session,ushort sequence,uint amount,CancellationToken token)
    {
        await AdvanceGuildsAsync(token);
        if(DonationStore is null||session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} actor
            ||Current(session,actor.Id) is not {} selected||_registry.Of(actor.Id) is not {} guild
            ||guild.Member(actor.Id) is not {} member||member.Account.Length!=0&&member.Account!=selected.Key.Account)
            return new("请先加入公会。");
        if(selected.RecentDonations.Contains(sequence))return new("请勿重复捐款。");
        uint limit=LocalGuildHallRules.FundsLimit(guild.GuardianLevel);
        if(guild.PublicFunds>=limit||amount>limit-guild.PublicFunds)
            return new($"公会资金上限为 {limit}，当前已有 {guild.PublicFunds}。");
        var before=new LocalGuildDonationTotal(guild.Id,guild.CreatedAt,guild.DonationsApplied);
        _donationRecovery=true;
        var command=new LocalGuildDonationCommand(actor.Id,selected.Key.Epoch,selected.Key.Generation,before,amount);
        if((await session.SubmitAsync(command,token)).Outcome is not LocalGuildFeeOutcome {Paid:true} paid)
            return new("捐款未成功，请在城镇确认可用金币。");
        selected.RecentDonations.Enqueue(sequence);
        if(selected.RecentDonations.Count>64)selected.RecentDonations.Dequeue();
        guild.DonationsApplied=checked(before.Total+amount);
        guild.PublicFunds+=amount;
        try{Commit();_donationRecovery=false;}
        catch(GuildSaveException e)
        {
            _log.LogWarning(e,"GuildDonationPending {Guild} {Amount}",guild.Id,amount);
            return new($"已扣 {amount} 金币，公会资金待恢复，请勿重复捐款。",paid.Assets);
        }
        return new($"已捐赠 {amount} 金币，公会资金现为 {guild.PublicFunds}。",paid.Assets,guild.Id);
    }
}
