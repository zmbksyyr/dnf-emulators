using System.Globalization;

namespace Citris60.Server;

/// <summary>
/// 装备修理报价扣费与副本穿戴装备磨损处理器
/// （1:1 对应 C++ handlers/equipment_durability.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    private static bool RepairNumber(
        Dictionary<string, List<List<string>>> fields,
        string tag,
        out int value)
    {
        value = 0;
        List<string> values = ItemScriptSectionHelpers.QuestValues(fields, tag);
        if (values.Count == 0)
            return !fields.ContainsKey(tag);

        return values.Count == 1 &&
               ItemScriptSectionHelpers.QuestInteger(values[0], out value) &&
               value >= -1;
    }

    private static bool RepairRates(string script, out double[] rates)
    {
        List<string> values = ItemScriptSectionHelpers.QuestValues(
            ItemScriptSectionHelpers.ReadQuestFields(script),
            "[repair cost rate by upgrade level]");

        rates = new double[100];
        Array.Fill(rates, 1.0);

        if (values.Count > rates.Length)
            return false;

        for (int i = 0; i < values.Count; i++)
        {
            if (!float.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float rate) ||
                !float.IsFinite(rate) ||
                rate < 0f)
            {
                return false;
            }

            rates[i] = rate;
        }

        return true;
    }

    internal DispatchResult Handle_REPAIR_EQUIP(WireFrame frame)
    {
        byte error = 19;
        byte space = byte.MaxValue;
        ushort slot = ushort.MaxValue;
        uint cost = 0;
        uint balance = 0;
        var changed = new List<CharacterItem>();

        if (character.selectedCharacterValid &&
            services.Pvf is not null &&
            (frame.Body.Length == 3 || frame.Body.Length == 16) &&
            ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(3)))
        {
            space = frame.Body[0];
            slot = BinaryHelpers.RdU16(frame.Body.AsSpan(1, 2));

            if ((space == 0 || space == 3) &&
                (slot == ushort.MaxValue || (space == 3 ? slot <= 22 : slot >= 3)) &&
                RepairRates(services.Pvf.ReadText("etc/upgrade.etc"), out double[] rates))
            {
                bool Quote(CharacterItem item, out uint maximum, out uint price)
                {
                    maximum = 0;
                    price = 0;

                    if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? path))
                        return true;

                    var fields = ItemScriptSectionHelpers.ReadQuestFields(services.Pvf.ReadText("equipment/" + path));
                    if (fields.Count == 0)
                        return false;

                    if (!RepairNumber(fields, "[durability]", out int durability) ||
                        durability < 0 ||
                        durability > ushort.MaxValue)
                    {
                        return false;
                    }

                    maximum = (uint)durability;
                    if (maximum == 0 || item.Durability == maximum)
                        return true;

                    int grade = -1;
                    int repair = -1;
                    int value = -1;
                    int sale = -1;

                    if (item.Durability > maximum ||
                        !RepairNumber(fields, "[grade]", out grade) ||
                        grade < 0 ||
                        !RepairNumber(fields, "[repair price]", out repair) ||
                        !RepairNumber(fields, "[value]", out value) ||
                        !RepairNumber(fields, "[price]", out sale))
                    {
                        return false;
                    }

                    if (repair < 0)
                        repair = value >= 0 ? value : sale;
                    if (repair < 0)
                        return false;

                    ulong product = (ulong)repair * ((ulong)grade + 5UL);
                    if (product > int.MaxValue)
                        return false;

                    double rate = item.EnhanceValue < (uint)rates.Length ? rates[item.EnhanceValue] : 1.0;
                    double amount = (double)(product / 10UL) * (double)0.1f /
                                    maximum * (maximum - item.Durability) * rate;

                    if (!double.IsFinite(amount) || amount < 0.0 || amount > int.MaxValue)
                        return false;

                    price = (uint)amount;
                    return true;
                }

                error = services.Characters.RepairEquipment(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    space,
                    slot,
                    Quote,
                    changed,
                    out cost,
                    out balance);
            }
            else
            {
                error = 17;
            }
        }

        var body = new ByteBuffer(8);
        body.U8(error != 0 ? (byte)0 : (byte)1);
        if (error != 0)
        {
            body.U8(error);
        }
        else
        {
            body.U32(balance);
            body.U8(space);
            body.U16(slot);
            character.selectedCharacter.Gold = balance;
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.REPAIR_EQUIP,
            Body = body.Raw(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        bool sent = TcpServer.SendAll(client, bytes);

        DnfLog.Info(
            "server",
            $"Citris equipment repair character={character.selectedCharacter.CharacterId} space={space} slot={slot} changed={changed.Count} cost={cost} gold={balance} error={error} sent={(sent ? 1u : 0u)}");
        return sent ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_USE_EQUIP(WireFrame frame)
    {
        byte error = 19;
        byte slot = frame.Body.Length == 0 ? byte.MaxValue : frame.Body[0];

        if ((frame.Body.Length == 1 || frame.Body.Length == 16) &&
            slot <= 22 &&
            character.selectedCharacterValid &&
            character.dungeon.activeDungeonId != 0 &&
            !character.dungeon.dungeonLoadingPending &&
            !character.dungeon.characterDead &&
            character.dungeon.towerFloor == 0 &&
            services.Pvf is not null)
        {
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem item = items[i];
                if (item.Space != 3 || item.SlotIndex != slot)
                    continue;

                if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? path))
                {
                    error = 17;
                    break;
                }

                ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText("equipment/" + path));
                if (!policy.Valid || policy.Durability == 0 || item.Durability == 0)
                {
                    error = 11;
                    break;
                }

                if (services.Characters.WearEquipment(character.selectedCharacter.CharacterId, item))
                    error = 0;
                break;
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error != 0 ? [0, error] : [1, slot],
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris equipment wear character={character.selectedCharacter.CharacterId} slot={slot} error={error}");
        return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
