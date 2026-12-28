using System.Text;

namespace Citris60.Server;

/// <summary>
/// 商城「当礼物赠送」收件人角色名查询（CN 60 客户端 CMD146）。
/// 请求体：u32 nameLen + name（无 NUL，16B 对齐补零）。
/// 应答布局沿用邮箱收件人查询（QUERY_CHARAC_INFO_MAILBOX）：[1, WireString(name), u16 level, u8 job, u8 grow_type, u8 1]；
/// 失败 [0, error]：2=参数非法 / 21=角色不存在 / 7=不能送给自己。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_QUERY_CASH_GIFT_RECIPIENT(WireFrame frame)
    {
        DispatchResult Reply(byte[] body) =>
            SendDirectMailFrame(1, frame.ProtocolId, body) ? DispatchResult.Continue : DispatchResult.Disconnect;

        if (!character.selectedCharacterValid)
            return DispatchResult.Continue;

        byte[] request = frame.Body;
        if (request.Length < 4)
            return Reply([0, 2]);

        uint length = BinaryHelpers.RdU32(request.AsSpan(0, 4));
        if (length == 0 ||
            length >= 30 ||
            request.Length < 4 + (int)length ||
            !ItemScriptSectionHelpers.AllZero(request.AsSpan(4 + (int)length)))
        {
            return Reply([0, 2]);
        }

        ReadOnlySpan<byte> nameSpan = request.AsSpan(4, (int)length);
        if (nameSpan.IndexOf((byte)0) >= 0)
            return Reply([0, 2]);

        string rawName = Encoding.Latin1.GetString(nameSpan);
        if (!services.Characters.FindMailRecipient(rawName, out CharacterRecord recipient, out bool foundRecipient))
            return Reply([0, 2]);
        if (!foundRecipient)
            return Reply([0, 21]);
        if (recipient.CharacterId == character.selectedCharacter.CharacterId)
            return Reply([0, 7]);
        if (recipient.Job >= 7)
            return Reply([0, 2]);

        byte[] recipientNameBytes = SocialSessionHelpers.EncodeWireBytes(recipient.Name, 30);
        var queryResult = new ByteBuffer(10 + recipientNameBytes.Length);
        queryResult.U8(1);
        queryResult.WireString(recipientNameBytes);
        queryResult.U16(recipient.Level);
        queryResult.U8(recipient.Job);
        queryResult.U8(recipient.GrowType);
        // 尾部：grow 之后客户端还会继续读取多个字段（本月收礼计数/状态等）。
        // 实测（n172/n173）：只发 grow 后 1 字节时，无论 0 或 1，客户端都显示红字「已超出对方接受上限(20个) / 下个月1日开始可赠送礼物」并禁用确认；
        // 在 grow 之后补足 1+32 个零字节后红字消失，弹出「确认赠送礼物吗?」→ 点券结算窗 → 客户端发 CMD67(赠送 mode=1) → 服务端 committed=1 → 收件人邮箱收到「商城礼物」（character_mail id=1, character_id=2, item=1）。
        queryResult.U8(0);
        for (int pad = 0; pad < 32; pad++)
            queryResult.U8(0);

        DnfLog.Info(
            "cash",
            $"gift recipient query character={character.selectedCharacter.CharacterId} recipient={recipient.CharacterId} level={recipient.Level} job={recipient.Job} grow={recipient.GrowType}");
        return Reply(queryResult.Raw());
    }
}