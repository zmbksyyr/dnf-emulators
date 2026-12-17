using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 完美装扮合成：一次性扣掉源合成器和装扮栏里的材料，并写入合成出的永久时装。
    public CharRow? CommitAbsoluteAvatarCompound(CharRow expected, AbsoluteAvatarPlan plan)
    {
        string state = WithAvatarInventory(WithInventory(expected.StateJson, plan.Inventory), plan.Avatars);
        var candidate = expected with { StateJson = state };
        if (!GetInventory(candidate).OrderBy(i => i.Slot).SequenceEqual(plan.Inventory.OrderBy(i => i.Slot))
            || !GetAvatarInventory(candidate).OrderBy(i => i.Slot).SequenceEqual(plan.Avatars.OrderBy(i => i.Slot)))
            return null;
        return CommitCharacterState(expected, state);
    }

    // 普通装扮合成：扣除 2 件材料和 1 个合成器，写入普通款式和可能触发的稀有款式。
    public CharRow? CommitCompoundAvatar(CharRow expected, CompoundAvatarPlan plan)
    {
        string state = WithAvatarInventory(WithInventory(expected.StateJson, plan.Inventory), plan.Avatars);
        var candidate = expected with { StateJson = state };
        if (!GetInventory(candidate).OrderBy(i => i.Slot).SequenceEqual(plan.Inventory.OrderBy(i => i.Slot))
            || !GetAvatarInventory(candidate).OrderBy(i => i.Slot).SequenceEqual(plan.Avatars.OrderBy(i => i.Slot)))
            return null;
        return CommitCharacterState(expected, state);
    }
}
