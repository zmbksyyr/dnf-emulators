namespace Serve100.Game;

// C44 的无限猫头鹰在当前房间打开个人仓库。背包整理会移动来源，按实例追踪。
public sealed record LocalCargoOwl(Guid InstanceId,Guid RunId,byte X,byte Y,uint DeathCycle)
{
    public static bool Matches(uint template)=>template is 51 or 2660234;

    internal static LocalPotionDefinition Definition(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState? run,LocalTownRecovery? recovery,LocalPotionUseCommand use,out LocalDungeonState? summoned)
    {
        if(assets.PersonalCargoCapacity==0 || (run is {Phase:not LocalDungeonPhase.Idle}
            ? !LocalAssetsRules.CanExchangeInDungeon(account,run,recovery)
            : account.Selected is {Town:38,Area:1}))
            throw new InvalidDataException("The storage owl cannot be summoned here");
        var source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==use.Slot);
        if(source is null||source.Template.TemplateId!=use.TemplateId||!Matches(use.TemplateId))
            throw new InvalidDataException("Storage owl is missing from the requested bag slot");
        summoned=run is {Phase:LocalDungeonPhase.Ready,Room:{} room}
            ?run with {CargoOwl=new(source.InstanceId,run.RunId,room.X,room.Y,run.DeathCycle)}:null;
        return new(use.TemplateId,source.Template.ResourceHash,1,255,ushort.MaxValue,null,null,3000,70)
            {ClientEffect=true};
    }

    internal static bool CanAccess(LocalAccountSnapshot account,LocalAssetsSnapshot assets,SessionSnapshot snapshot)
    {
        var run=snapshot.Get<LocalDungeonState>();
        return run is {CargoOwl:{} owl,Room:{} room} && run.RunId==owl.RunId && run.DeathCycle==owl.DeathCycle
            && room.X==owl.X && room.Y==owl.Y
            && LocalAssetsRules.CanExchangeInDungeon(account,run,snapshot.Get<LocalTownRecovery>())
            && snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run)!=true
            && LocalItemRules.All(assets).Any(x=>x.InstanceId==owl.InstanceId&&x.Location==0&&Matches(x.Template.TemplateId));
    }
}
