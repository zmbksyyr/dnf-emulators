using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Native 1008460: manual cards require space; C70's automatic free claim can
// split the frozen draw between the inventory and one atomic mail request.
internal static class Cn110CardDelivery
{
    public static bool Claim(CharacterRecord character, QuestAdventureState run, bool paid, bool allowMail,
        Cn115ContentRewards rewards, Cn115Inventory inventory, Cn115DevilContracts? contracts)
    {
        var plan = run.Cards ?? throw new InvalidDataException("Cards are not frozen");
        if (paid && !plan.FreeClaimed) return false;
        if (paid ? plan.PaidClaimed : plan.FreeClaimed) return true;
        var stored = inventory.Items(character);
        var draws = paid ? plan.Paid : plan.Free;
        var delivery = allowMail ? rewards.AllocateWithMail(stored, draws, inventory.AvatarLastSlot(character)) : null;
        var direct = allowMail ? delivery?.Direct : rewards.Allocate(stored, draws, inventory.AvatarLastSlot(character));
        if (direct == null) return false;
        uint gold = checked(direct.Gold + (paid ? 0 : run.ClearGold.GetValueOrDefault()));
        var devil = paid && plan.ContractGoldCard ? contracts?.PlanUse(character.AccountId, character.Id, 0) : null;
        if (paid && plan.ContractGoldCard && devil == null) return false;
        string key = "ordinary:" + run.RunId + ":" + (paid ? "paid-card" : "free-card");
        SpecialDungeonMail? mail = null;
        if (delivery?.Mail.Length > 0)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var id = MailRequestId(run, character.Id, key);
            mail = new(id, "副本通关奖励", now, checked(now + 2592000), delivery.Mail);
        }
        if (!inventory.ApplyCardReward(character, key, gold, paid ? plan.Cost : 0,
            direct.Inventory, stored, devil, mail)) return false;
        if (paid) plan.PaidClaimed = true;
        else
        {
            plan.FreeClaimed = true;
            run.ClearGoldClaimed = true;
        }
        return true;
    }

    // Unlike inventory receipts, mail request ids are global. R175 members share a run id.
    internal static Guid MailRequestId(QuestAdventureState run, long characterId, string key)
    {
        string mailKey = Cn115OrdinaryCards.CardParty(run) != null ? $"{key}:{characterId}" : key;
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(mailKey)).AsSpan(0, 16));
    }

    // Native 949230: same eight-seat layout, with a two-byte error following
    // the unsuccessful flag. Keep this compatibility projection out of the DLL.
    public static byte[] Layout(ushort? error = null, QuestAdventureState? run = null)
    {
        byte[] seats = run != null && Cn115OrdinaryCards.CardParty(run) is { } team
            ? Cn115QuestAdventure.SnapshotMembersR175(run, team).Where(m => m.Current).Select(m => m.Seat).ToArray()
            : new byte[] { 0 };
        byte[] normal = DungeonCardSelectionCn115.Layout(seats);
        if (!error.HasValue) return normal;
        var result = new byte[normal.Length + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), error.Value);
        normal.AsSpan(1).CopyTo(result.AsSpan(3));
        return result;
    }
}
