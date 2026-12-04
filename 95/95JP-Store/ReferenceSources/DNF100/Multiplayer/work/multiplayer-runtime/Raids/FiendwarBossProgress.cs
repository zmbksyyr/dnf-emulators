namespace Dnf100.Multiplayer.Raids;

// 改编自 servers5a9 b113652 AntonRaidBattle.FiendwarBoss.cs。
// 只处理已经验证来源的场景主机报告；连接、轮次、场景和存档归属由调用方检查。
// 此计算不发送成功包，不消费门票，不发奖励，也不替代正式副本入场。
internal static class FiendwarBossProgress
{
    internal static int ElementState(FiendwarElement element)=>element switch
    {
        FiendwarElement.Attribute=>5,FiendwarElement.Fire=>6,FiendwarElement.Ice=>7,FiendwarElement.Wind=>8,
        _=>throw new ArgumentOutOfRangeException(nameof(element))
    };

    internal static FiendwarBossRound? Apply(FiendwarBossRound before,Guid expectedRound,FiendwarWorld side,
        FiendwarClient100Commands.BossReport report,DateTimeOffset now,TimeSpan window,TimeSpan grace,int nextChoice=0)
    {
        if(before.Id!=expectedRound||before.Joined||window<=TimeSpan.Zero||grace<TimeSpan.Zero)return null;
        var progress=before.Side(side);
        if(report.Operation==FiendwarClient100Commands.BossOperation.Mechanism)
        {
            if(progress.Element is not {} element||report.Value!=ElementState(element))return null;
            return before.CompleteMechanism(side,element,now,window,nextChoice);
        }
        if(report.Operation is not (FiendwarClient100Commands.BossOperation.Progress or FiendwarClient100Commands.BossOperation.Save)||
            report.Value>100||before.MaxHp!=100||progress.Stage!=FiendwarWorldStage.DamageWindow||progress.WindowEnd is not {} end||
            now>end+grace||report.Operation==FiendwarClient100Commands.BossOperation.Progress&&now==end+grace)return null;
        ulong remaining=Math.Min(report.Value,before.RemainingHp);
        progress=progress with{Damage=Math.Max(progress.Damage,before.RemainingHp-remaining)};
        var changed=side==FiendwarWorld.Black?before with{Black=progress}:before with{White=progress};
        if(report.Operation==FiendwarClient100Commands.BossOperation.Save)
            changed=changed.Save(side,now<end?end:now)!;
        return changed.Join()??changed;
    }

    internal static FiendwarBossRound Expire(FiendwarBossRound before,DateTimeOffset now,TimeSpan grace)
    {
        if(grace<TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(grace));
        if(before.Joined)return before;
        var changed=before;
        foreach(var side in Enum.GetValues<FiendwarWorld>())
            if(changed.Side(side) is {Stage:FiendwarWorldStage.DamageWindow,WindowEnd:{} end}&&now>=end+grace)
                changed=changed.Save(side,now)!;
        return changed.Join()??changed;
    }

    internal static Dictionary<string,int> Symbols(FiendwarBossRound round)
    {
        if(round.MaxHp!=100)throw new InvalidDataException("100 boss symbols use HP percentages");
        var values=new Dictionary<string,int>{{"[boss pattern state]",1111}};
        foreach(var side in Enum.GetValues<FiendwarWorld>())
        {
            var progress=round.Side(side);var prefix=side==FiendwarWorld.Black?"top":"bot";
            int hp=checked((int)(round.Joined?round.RemainingHp:round.RemainingHp-Math.Min(round.RemainingHp,progress.Damage)));
            values[$"[{prefix} boss state]"]=progress.Element is {} element?ElementState(element):9;
            values[$"[{prefix} boss hp]"]=hp;values[$"[{prefix} boss view hp]"]=hp;
        }
        return values;
    }
}
