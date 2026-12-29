namespace Citris60.Server;

/// <summary>
/// 瞬间移动药剂（CMD 251 / TELEPORT）与城镇 COS 变身道具（CMD 224 / 225）处理器。
/// </summary>
public sealed partial class ServerSession
{
    /// <summary>
    /// 解析目标城镇脚本中的首个非门区公共 [area] 及其地图可行走安全落点坐标。
    /// </summary>
    private static bool TryResolveTeleportDestination(
        PvfReader pvf,
        byte targetTownId,
        out byte targetArea,
        out ushort targetX,
        out ushort targetY)
    {
        targetArea = 0;
        targetX = 474;
        targetY = 336;

        if (!PvfScriptHelpers.FindListPath(pvf.ReadText("town/town.lst"), targetTownId, out string townPath))
            return false;

        string townText = pvf.ReadText("town/" + PvfScriptHelpers.LowerPath(townPath));
        if (string.IsNullOrEmpty(townText))
            return false;

        var tokens = PvfScriptHelpers.ItemScriptTokens(townText);
        bool foundPublicArea = false;
        string selectedMapPath = string.Empty;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[area]")
                continue;

            int end = tokens.IndexOf("[/area]", i + 1);
            if (end < 0)
                end = tokens.Count;

            if (i + 1 < end &&
                PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint parsedArea) &&
                parsedArea <= byte.MaxValue)
            {
                bool isGate = false;
                for (int k = i + 1; k < end; k++)
                {
                    if (tokens[k] == "`[gate]`")
                    {
                        isGate = true;
                        break;
                    }
                }

                if (!isGate)
                {
                    targetArea = (byte)parsedArea;
                    if (i + 2 < end)
                    {
                        string rawMap = tokens[i + 2];
                        if (rawMap.Length >= 3 && rawMap[0] == '`' && rawMap[^1] == '`')
                            selectedMapPath = rawMap[1..^1];
                    }
                    foundPublicArea = true;
                    break;
                }
            }

            i = end;
        }

        if (!foundPublicArea)
        {
            if (!PvfScriptHelpers.TownLoginArea(townText, out targetArea))
                return false;
            DisjointShopRuleHelpers.DisjointShopAreaMap(townText, targetArea, out selectedMapPath);
        }

        if (!string.IsNullOrEmpty(selectedMapPath))
        {
            string mapText = pvf.ReadText("map/" + PvfScriptHelpers.LowerPath(selectedMapPath));
            if (!string.IsNullOrEmpty(mapText))
            {
                if (DisjointShopRuleHelpers.DisjointShopPosition(mapText, 474, 336))
                {
                    targetX = 474;
                    targetY = 336;
                }
                else
                {
                    var mapTokens = PvfScriptHelpers.ItemScriptTokens(mapText);
                    int it = mapTokens.IndexOf("[virtual movable area]");
                    int end = it >= 0 ? mapTokens.IndexOf("[/virtual movable area]", it + 1) : -1;
                    if (it >= 0 && end > it + 4 && ((end - it - 1) % 4) == 0)
                    {
                        Span<long> box = stackalloc long[4];
                        bool validBox = true;
                        for (int k = 0; k < 4; k++)
                        {
                            if (!ItemScriptSectionHelpers.StrictInt64(mapTokens[it + 1 + k], out box[k]))
                            {
                                validBox = false;
                                break;
                            }
                        }

                        if (validBox && box[2] > 0 && box[3] > 0)
                        {
                            targetX = (ushort)Math.Clamp(box[0] + box[2] / 2L, 0L, ushort.MaxValue);
                            targetY = (ushort)Math.Clamp(box[1] + box[3] / 2L, 0L, ushort.MaxValue);
                        }
                    }
                }
            }
        }

        return true;
    }

    // 60ACT8 客户端传送药剂命令号是 254（内部枚举 TELEPORT=256），回包须回显客户端原号，见 replyProtocolId。
    internal DispatchResult Handle_TELEPORT(WireFrame frame, ushort replyProtocolId = 0)
    {
        ushort echoId = replyProtocolId != 0 ? replyProtocolId : (ushort)ClientCommand.TELEPORT;
        var codec = new WireCodec(services.Config.Mode);
        DispatchResult ReplyResult(byte ok)
        {
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = echoId,
                // 对照原版 A12（CitrisCore 协议）：失败回 [0, 19]；2009 前端保持原来的 [0]。成功都是 [1]
                Body = ok != 0 ? [ok] : (_frontend.Profile == FrontendProfile.CitrisCore ? [0, 19] : [0]),
            };
            byte[] bytes = codec.EncodeServer(reply);
            return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        bool validLength = frame.Body.Length >= 4 &&
                           (frame.Body.Length == 4 || ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(4)));
        if (!validLength ||
            !character.selectedCharacterValid ||
            character.characterLease is not { IsActive: true } lease ||
            lease.CharacterId != character.selectedCharacter.CharacterId ||
            !character.areaInitialized ||
            character.dungeon.activeDungeonId != 0 ||
            character.dungeon.dungeonLoadingPending ||
            character.dungeon.characterDead ||
            character.disjointShop.Open ||
            services.Pvf is null)
        {
            return ReplyResult(0);
        }

        ushort slot = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
        byte space = frame.Body[2];
        byte targetTownId = frame.Body[3];
        if (space != 0 || targetTownId is < 1 or > 6)
            return ReplyResult(0);

        long charId = character.selectedCharacter.CharacterId;

        // 天界（targetTownId == 6）准入校验：非 GM 需达到 55 级或已完成根特前置任务 4414
        if (targetTownId == 6 && !services.Characters.GmEnabled(accountId))
        {
            if (character.selectedCharacter.Level < 55 &&
                !services.Characters.CompletedQuests(charId).Contains(4414))
            {
                return ReplyResult(0);
            }
        }

        long now = UnixNow();
        if (services.Characters.IsTimedItemCooling(charId, 2600014, now))
            return ReplyResult(0);

        List<CharacterItem> items = services.Characters.ListItems(charId);
        CharacterItem? source = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Space == 0 && items[i].SlotIndex == slot)
            {
                source = items[i];
                break;
            }
        }

        if (source is null ||
            source.ItemKey != 2600014 ||
            source.ItemCount == 0 ||
            (source.ExpiresAt != 0 && source.ExpiresAt <= now))
        {
            return ReplyResult(0);
        }

        if (!TryResolveTeleportDestination(
                services.Pvf,
                targetTownId,
                out byte targetArea,
                out ushort targetX,
                out ushort targetY))
        {
            return ReplyResult(0);
        }

        const byte targetDirection = 5;
        if (!services.Characters.ConsumeSlotWithTimedState(
                charId,
                0,
                slot,
                2600014,
                source.ItemCount,
                unlimited: false,
                groupId: 2600014,
                coolSeconds: 10,
                effectSeconds: 0,
                nowSec: now))
        {
            return ReplyResult(0);
        }

        if (!services.Characters.UpdateArea(charId, targetTownId, targetArea, targetX, targetY, targetDirection))
            return DispatchResult.Disconnect;

        character.selectedCharacter.Town = targetTownId;
        character.selectedCharacter.Area = targetArea;
        character.selectedCharacter.X = targetX;
        character.selectedCharacter.Y = targetY;
        character.selectedCharacter.Direction = targetDirection;
        character.selectedCharacter.DisguiseType = 0;
        character.selectedCharacter.DisguiseTargetId = 0;
        character.selectedCharacter.DisguiseExpiresAt = 0;

        // 严格回复 1 字节 TELEPORT：[1]
        var okReply = new WireFrame
        {
            Type = 1,
            ProtocolId = echoId,
            Body = [1],
        };
        if (!TcpServer.SendAll(client, codec.EncodeServer(okReply)))
            return DispatchResult.Disconnect;

        // 同步药剂槽位剩余数量（用尽则发 uint.MaxValue 清空槽位）
        CharacterItem updatedSlot;
        if (source.ItemCount > 1)
        {
            updatedSlot = source.Clone();
            updatedSlot.ItemCount = source.ItemCount - 1;
        }
        else
        {
            updatedSlot = new CharacterItem
            {
                Space = 0,
                SlotIndex = slot,
                ItemKey = uint.MaxValue,
                ItemCount = 0,
            };
        }

        var slotSync = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
            Body = InventoryPackets.BuildInventorySync(0, [updatedSlot]),
        };
        if (!TcpServer.SendAll(client, codec.EncodeServer(slotSync)))
            return DispatchResult.Disconnect;

        if (!syncTimedItems() || !enterTownPresence(false))
            return DispatchResult.Disconnect;

        DnfLog.Info(
            "server",
            $"Citris teleport potion character={charId} slot={slot} town={targetTownId} area={targetArea} x={targetX} y={targetY}");
        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_DISGUISE(WireFrame frame)
    {
        if (!character.selectedCharacterValid)
            return DispatchResult.Continue;

        if (frame.ProtocolId == (ushort)ClientCommand.DISGUISE_REQUEST)
        {
            if (frame.Body.Length < 3 ||
                !character.areaInitialized ||
                character.dungeon.activeDungeonId != 0 ||
                character.dungeon.characterDead)
            {
                return DispatchResult.Continue;
            }

            byte disguiseType = frame.Body[0];
            ushort targetId = BinaryHelpers.RdU16(frame.Body.AsSpan(1, 2));
            if (disguiseType is not (1 or 2) || targetId == 0)
                return DispatchResult.Continue;

            character.selectedCharacter.DisguiseType = disguiseType;
            character.selectedCharacter.DisguiseTargetId = targetId;
            character.selectedCharacter.DisguiseExpiresAt = UnixNow() + 300L;

            // DISGUISE_REQUEST 不发 Reply 包，直接广播并向自身刷新城镇 USERINFO 外观
            refreshTownPresence(includeSelf: true);
            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (frame.ProtocolId == (ushort)ClientCommand.DISGUISE_CANCEL)
        {
            bool wasDisguised = character.selectedCharacter.DisguiseType != 0;
            character.selectedCharacter.DisguiseType = 0;
            character.selectedCharacter.DisguiseTargetId = 0;
            character.selectedCharacter.DisguiseExpiresAt = 0;

            if (wasDisguised && character.areaInitialized && character.dungeon.activeDungeonId == 0)
            {
                refreshTownPresence(includeSelf: true);
                if (!flushTownPresence())
                    return DispatchResult.Disconnect;
            }

            return DispatchResult.Continue;
        }

        return DispatchResult.Continue;
    }
}
