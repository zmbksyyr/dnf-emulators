using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private ExpeditionSnapshot? NewPrivilege(CharRow row)
    {
        var team = AdventureData(row.AccountId);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var old = team.Data.Privilege;
        if (old != null && (old.Forever || old.Until > now)) return null;
        team.Data.Privilege = new PrivilegePass(now, now + 30L * 86400, 8)
        {
            LastDay = TrialDay(), Days = 1
        };
        return team;
    }

    internal static int CrystalCoal(long item) => item switch
    {
        490023726 => 1250, 490023727 => 1500, 490023728 => 1750, 490023729 => 10000,
        _ => 0
    };

    internal CharRow? UseAccountItem(CharRow row, ushort slot, long item)
    {
        var inv = GetInventory(row);
        int at = inv.FindIndex(x => x.Slot == slot && x.ItemId == item && x.Count > 0);
        if (at < 0) return null;
        long left = inv[at].Count - 1;
        if (left == 0) inv.RemoveAt(at);
        else inv[at] = (slot, item, left);
        if (item == 490708180)
        {
            var team = NewPrivilege(row);
            return team == null ? null : CommitTeamAndCharacter(row, team, WithInventory(row.StateJson, inv), row.Level);
        }
        var state = GetSeason(row.AccountId);
        state.Reset(DateTimeOffset.UtcNow);
        if (item is 490708546 or 490706046)
        {
            if (state.Mileage > int.MaxValue - 501) return null;
            state.Mileage += 501;
        }
        else
        {
            int amount = CrystalCoal(item);
            if (amount == 0) return null;
            state.Mines.Initialize(state);
            if (state.Mines.Coal > int.MaxValue - amount) return null;
            state.Mines.Coal += amount;
        }
        return SaveSeason(row, state, inv);
    }

    private static bool AddPetFood(List<PetItem> pets, long amount)
    {
        if (amount <= 0 || amount > int.MaxValue) return false;
        int at = pets.FindIndex(p => PetInventory.IsFoodSlot(p.Slot) && p.Item == 24);
        if (at < 0)
        {
            int slot = FirstFreeSlot(pets.Select(p => p.Slot).ToHashSet(), 216, 271);
            if (slot < 0) return false;
            pets.Add(new PetItem(slot, 24, (uint)amount));
        }
        else
        {
            var old = pets[at];
            if (amount + old.Serial > int.MaxValue) return false;
            pets[at] = old with { Serial = old.Serial + (uint)amount };
        }
        return true;
    }

    internal CharRow NormalizePetFood(CharRow row)
    {
        var inv = GetInventory(row);
        var food = inv.Where(x => x.ItemId == 24 && x.Count > 0).ToArray();
        if (food.Length == 0) return row;
        var pets = PetInventory.Read(row);
        foreach (var stack in food)
        {
            if (!AddPetFood(pets, stack.Count)) return row;
            inv.Remove(stack);
        }
        return CommitCharacterState(row, PetInventory.Write(WithInventory(row.StateJson, inv), pets)) ?? row;
    }

    internal CharRow? FeedPet(CharRow row, byte list, ushort slot)
    {
        var pets = PetInventory.Read(row);
        int at = pets.FindIndex(p => p.Slot == 1000 && p.Serial > 0 && p.Satiety < 100);
        if (at < 0) return null;
        pets[at] = pets[at] with { Satiety = (byte)Math.Min(100, pets[at].Satiety + 30) };
        string json = row.StateJson;
        if (list == 7 && PetInventory.IsFoodSlot(slot))
        {
            int index = pets.FindIndex(p => p.Slot == slot && p.Item == 24 && p.Serial > 0);
            if (index < 0) return null;
            if (pets[index].Serial == 1) pets.RemoveAt(index);
            else pets[index] = pets[index] with { Serial = pets[index].Serial - 1 };
        }
        else if (list == 0)
        {
            var inv = GetInventory(row);
            int index = inv.FindIndex(x => x.Slot == slot && x.ItemId == 24 && x.Count > 0);
            if (index < 0) return null;
            if (inv[index].Count == 1) inv.RemoveAt(index);
            else inv[index] = (slot, 24, inv[index].Count - 1);
            json = WithInventory(json, inv);
        }
        else return null;
        return CommitCharacterState(row, PetInventory.Write(json, pets));
    }
}

public sealed partial class GameServer
{
    private async Task<bool> TryUseAccountItemAsync(Stream stream, GameSession s, ushort slot,
        long item, byte[] body, uint? action)
    {
        bool coal = CharStore.CrystalCoal(item) > 0;
        if (!coal && item is not (490708546 or 490706046 or 490708180)) return false;
        // V34 checks the physical item. Never use the packet as an amount or a reward id.
        bool valid = action.HasValue
            ? (coal ? action == 140 : item == 490708180 ? action > 0 : action == 72)
            : BitConverter.ToUInt32(body, 7) == 0 || BitConverter.ToUInt32(body, 7) == item;
        valid &= CurrentPlayer(s) && s.Phase == "Town" && s.Selected.AccountId == s.Account &&
            (!coal || Activities.Active(Festival.Mining)) && (item != 490708180 || Activities.Active(2484));
        var saved = valid ? _store.UseAccountItem(s.Selected, slot, item) : null;
        _log.Write($"DIAG account-use char={s.Selected.Id} item={item} slot={slot} action={action} ok={saved!=null}");
        if (saved == null)
        {
            if (action.HasValue) await SendTicket507FailAsync(stream, s, slot, action.Value);
            else await SendAsync(stream, s, 1, 44, Packets.Fail(20), "account-use-fail44");
            return true;
        }
        ApplyTicketRow(s, saved);
        if (action.HasValue)
            await SendAsync(stream, s, 1, 507, [1, ..BitConverter.GetBytes(slot), 0, ..BitConverter.GetBytes(action.Value)], "account-use507");
        else await SendAsync(stream, s, 1, 44, [1, ..body[..7], ..BitConverter.GetBytes((uint)item)], "account-use44");
        await SendUsedStackAsync(stream, s, slot);
        if (coal) await PublishFestivalPanelsAsync(stream, s, _store.GetSeason(s.Account), Festival.Mining);
        else if (item == 490708180) await PublishPrivilegeAsync(stream, s);
        else await SendMileageAsync(stream, s);
        return true;
    }

    private Task SendUsedStackAsync(Stream stream, GameSession s, ushort slot)
    {
        var left = CharStore.GetInventory(s.Selected).FirstOrDefault(x => x.Slot == slot);
        return SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left.Count > 0 ? left.ItemId : uint.MaxValue, left.Count), "used-stack14");
    }

    private async Task FeedPetAsync(Stream stream, GameSession s, byte list, ushort slot, byte[] body, uint code)
    {
        var saved = CurrentPlayer(s) && s.Selected.AccountId == s.Account && s.Phase is "Town" or "Dungeon" && code is 0 or 24
            ? _store.FeedPet(s.Selected, list, slot) : null;
        if (saved == null)
        {
            await SendAsync(stream, s, 1, 44, Packets.Fail(20), "pet-food-denied44");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 44, [1, ..body[..7], ..BitConverter.GetBytes(24u)], "pet-food44");
        if (list == 0) await SendUsedStackAsync(stream, s, slot);
        await SendPetsAsync(stream, s);
    }
}
