using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalOculusBossEquipmentPlan(string Policy,string Hash,uint Epic,uint Mythic,uint Outcome,byte Pool,
    uint TotalWeight,uint Draw,uint Start,uint Weight,LocalDungeonDropReward? Reward);
public interface ILocalOculusBossEquipmentCatalog
{
    string Hash {get;}
    LocalOculusBossEquipmentPlan Plan(Guid run,ushort actor,Func<uint,uint>? random=null);
}
public static class LocalOculusBossEquipmentRules
{
    public const string Policy="OculusBossEquipment/user-authorized-wisdom-reference;PVF-area78-pools2-3;one-exclusive-draw/v1";
    public const uint Denominator=1000000,ReferenceEpic=100000,ReferenceMythic=600;
    public static void Validate(LocalOculusBossEquipmentPlan plan)
    {
        if(plan.Policy!=Policy||plan.Hash is not {Length:64}||!plan.Hash.All(Uri.IsHexDigit)
            ||(ulong)plan.Epic+plan.Mythic>Denominator||plan.Outcome>=Denominator)
            throw new InvalidDataException("Oculus equipment outcome lacks its frozen reference probability policy");
        byte pool=plan.Outcome<plan.Mythic?(byte)3:plan.Outcome<(ulong)plan.Mythic+plan.Epic?(byte)2:(byte)0;
        if(pool!=plan.Pool)throw new InvalidDataException("Oculus equipment outcome changed its exclusive interval");
        if(pool==0)
        {
            if(plan.Reward is not null||plan.TotalWeight!=0||plan.Draw!=0||plan.Start!=0||plan.Weight!=0)
                throw new InvalidDataException("Oculus empty equipment outcome contains a fabricated item");
            return;
        }
        if(plan.TotalWeight==0||plan.Weight==0||plan.Draw<plan.Start||(ulong)plan.Draw>=(ulong)plan.Start+plan.Weight
            ||(ulong)plan.Start+plan.Weight>plan.TotalWeight||plan.Reward is not {Template:{} template} reward
            ||template.MinimumLevel!=100||template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
            ||reward.StackCount!=0||pool==3!=(template.MythologyHash is not null))
            throw new InvalidDataException("Oculus equipment row differs from the frozen weighted PVF choice");
        LocalDungeonDropRules.ValidateReward(reward);
    }
}
