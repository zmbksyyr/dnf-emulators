#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory
{
    public Cn110AvatarExpansion? AvatarCapacity { get; set; }
    public int AvatarLastSlot(CharacterRecord character) => AvatarLastSlot(character.AccountId, character.Id);
    public int AvatarLastSlot(long account, long character) => AvatarCapacity?.LastSlot(account, character) ?? Math.Min(639, options.AvatarBagLastSlot);

    // Native RVA e512e0: N13 space1 counts extra slots above the client's base120,
    // including already-owned legacy high slots in the visible snapshot.
    public ushort AvatarWireExpansion(CharacterRecord character, IReadOnlyList<InventoryItemRecord> owned)
    {
        int last = Math.Max(AvatarLastSlot(character), owned.Where(row => row.Address.Space == 1).Select(row => (int)row.Address.Slot).DefaultIfEmpty(-1).Max());
        return checked((ushort)Math.Max(0, last + 1 - 120));
    }
}
