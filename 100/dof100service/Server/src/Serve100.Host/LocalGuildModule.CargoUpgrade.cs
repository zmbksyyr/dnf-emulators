using Serve100.Game;
using Serve100.Protocol;
using P = Serve100.Protocol.LocalGuildPackets;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    // 背包和扩容回执一起提交到玩家库。公会文件同时保存新容量和积分，
    // 如果在两次保存之间退出，首次读公会时按原容量补记，已经生效的档位不再扣费。
    private bool _upgradeRecovery=true;
    private async ValueTask RecoverCargoUpgradesAsync(CancellationToken token)
    {
        if(!_upgradeRecovery||CargoStore is null)return;
        var grants=await CargoStore.ReadGuildUpgradesAsync(token);
        bool changed=false;
        foreach(var grant in grants)
        {
            if(_registry.Find(grant.Guild) is not {} guild||guild.CreatedAt!=grant.Created||guild.CargoCapacity>grant.From)continue;
            if(guild.CargoCapacity!=grant.From||LocalGuildUpgradeCost.For(grant.From) is not {} cost||guild.GuildPoints<cost.Points)
                throw new InvalidDataException("Guild storage upgrade conflicts with saved guild");
            guild.ChangePoints(grant.Name,2,-(long)cost.Points,grant.At);
            guild.CargoCapacity=cost.Capacity;
            changed=true;
        }
        if(changed)Commit();
        _upgradeRecovery=false;
    }

    private async ValueTask<string> UpgradeCargoAsync(WirePacket packet,RouteContext context,LocalGuildCharacter self,Selection selected,
        List<Func<ValueTask>> after,CancellationToken token)
    {
        var guild=_registry.Of(self.Id);
        if(!CargoTransfersEnabled||CargoStore is null||guild is null||selected.OpenCargo!=guild.Id||selected.LastCargoUpgrade==(guild.Id,packet.Sequence)
            ||guild.Member(self.Id)?.Grade is not (LocalGuildRules.MasterGrade or LocalGuildRules.ViceGrade)
            ||!guild.Can(self.Id,LocalGuildRules.Cargo))
        {await Ack(context,packet,P.Fail((ushort)LocalGuildError.Forbidden),token);return "upgrade forbidden";}
        if(LocalGuildUpgradeCost.For(guild.CargoCapacity) is not {} cost||guild.GuildPoints<cost.Points)
        {await Ack(context,packet,P.Fail(P.ErrorState),token);return "no storage tier or insufficient points";}
        var grant=new LocalGuildUpgrade(guild.Id,guild.CreatedAt,guild.CargoCapacity,self.Name,Now);
        _upgradeRecovery=true;
        var payment=await context.Session.SubmitAsync(new LocalGuildUpgradeCommand(self.Id,grant),token);
        if(payment.Outcome is not LocalGuildFeeOutcome {Paid:true} paid)
        {await Ack(context,packet,P.Fail(P.ErrorState),token);return "storage upgrade payment rejected";}
        selected.LastCargoUpgrade=(guild.Id,packet.Sequence);
        await RecoverCargoUpgradesAsync(CancellationToken.None);
        await Ack(context,packet,P.Ok(),token);
        await Notice(context,13,LocalAssetsModule.BagPacket(paid.Assets),token);
        await Notice(context,P.CargoNoticeOpcode,CargoSnapshot(guild),token);
        after.Add(()=>PublishCargoAsync(guild.Id,self.Id,token));
        after.Add(()=>PublishGuildAsync(guild.Id,0,token));
        return $"storage upgraded guild={guild.Id} capacity={guild.CargoCapacity}";
    }
}
