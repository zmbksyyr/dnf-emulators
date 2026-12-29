namespace Citris60.Server;

/// <summary>
/// 装备锁加锁、72 小时申请解锁、取消解锁与定时状态同步处理器
/// （1:1 对应 C++ handlers/item_locks.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_ITEM_LOCK(WireFrame frame)
    {
        byte error = 19;
        uint remaining = 0;
        byte action = unchecked((byte)(frame.ProtocolId - 286));
        byte[] body = frame.Body;
        bool act8EchoSuccess = false;

        if (character.selectedCharacterValid &&
            character.dungeon.activeDungeonId == 0 &&
            body.Length >= 3 &&
            (body.Length == 3 || body.Length == 16) &&
            ItemScriptSectionHelpers.AllZero(body.AsSpan(3)))
        {
            byte space = body[0];
            ushort slot = BinaryHelpers.RdU16(body.AsSpan(1, 2));
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);

            CharacterItem? found = null;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Space == space && items[i].SlotIndex == slot)
                {
                    found = items[i];
                    break;
                }
            }

            error = 21;
            if (found is not null)
            {
                ItemDefinition rule = services.ResolveItemDefinition(found.ItemKey);
                error = 19;
                if (rule.Valid &&
                    !rule.Stackable &&
                    found.CreatureUid == 0 &&
                    (space == 0 || space == 1 || space == 2 || space == 3 || space == 7))
                {
                    error = services.Characters.ChangeItemLock(
                        character.selectedCharacter.CharacterId,
                        found,
                        action,
                        out remaining);
                }
            }

            // 60ACT8 实测（n178，2026-12-19 05:13:09）：打开邮箱「发送邮件」页签时客户端发 288（16B，35 00 00 …）。
            // 按 (space=body[0], slot=u16@1) 解读得到 space=0x35 找不到物品 → 回 00 15 失败包，客户端弹 "UnKown"
            // 且金币/余额显示成 0x30303030。该包在 ACT8 的语义未定，这里按「无副作用的取消解锁成功」原样回显
            // （U8 1 + 请求前 3 字节），不写 DB、不推 270 锁列表。
            if (action == 2 && body.Length == 16 && error == 21 && body[0] > 7)
            {
                error = 0;
                act8EchoSuccess = true;
            }
        }

        var outBuf = new ByteBuffer(8);
        outBuf.U8(error != 0 ? (byte)0 : (byte)1);
        if (error != 0)
        {
            outBuf.U8(error);
            if (action == 1)
                outBuf.U32(0);
        }
        else
        {
            outBuf.U8(body[0]);
            outBuf.U16(BinaryHelpers.RdU16(body.AsSpan(1, 2)));
            if (action == 1)
                outBuf.U32(remaining);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = outBuf.Raw(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris item-lock character={character.selectedCharacter.CharacterId} action={action} remaining={remaining} error={error} echo={act8EchoSuccess}");

        // 60ACT8 实测结论（n180，2026-12-19 08:36）：
        // 打开邮箱「发送邮件」页签时客户端会发 id=288（16B，首字节每次随机：0x35/0x22/0x5E，后 15B 全 0），
        // 这是客户端拿未初始化数据带出来的包，不是真正的解锁取消请求。
        // 无论回失败包 [0,21] 还是回成功 echo，客户端都会把金币/余额读成 0x30303030(=ASCII "0000") 并把「发送」弄灰；
        // 不回包时余额/手续费显示全部正确（47,395 → 46,245），且客户端不会再发 234 回执。故此处直接丢弃不回包。
        if (act8EchoSuccess)
            return DispatchResult.Continue;

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        return error == 0 && !act8EchoSuccess && !syncItemLocks(true) ? DispatchResult.Disconnect : DispatchResult.Continue;
    }

    internal bool syncItemLocks(bool force = false)
    {
        if (!character.selectedCharacterValid)
            return true;

        ulong now = TickMs();
        if (!force && now < nextItemLockSync)
            return true;

        nextItemLockSync = now + 1000;
        var rows = new List<ItemLockState>();
        if (!services.Characters.ListItemLocks(character.selectedCharacter.CharacterId, rows))
            return false;

        byte[] body = RequestPackets.BuildItemLockList(rows);
        if (!force && body.AsSpan().SequenceEqual(lastItemLockSync))
            return true;

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 270,
            Body = body,
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(notice);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        lastItemLockSync = body;
        return true;
    }
}
