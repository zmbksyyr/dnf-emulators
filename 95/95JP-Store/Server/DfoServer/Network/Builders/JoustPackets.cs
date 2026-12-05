using System.Buffers.Binary;
using DfoServer.Game.Joust;

namespace DfoServer.Network.Builders;

internal static class JoustPackets
{
    const int RosterRecordSize = 11;
    const int HistoryRecordSize = 7;

    // 1244：开场状态 {u16 round, u8 state}。state=1 初始化原生马战窗口门禁。
    public static byte[] State(ushort round, byte state)
    {
        var body = new byte[3];
        BinaryPrimitives.WriteUInt16LittleEndian(body, round);
        body[2] = state;
        return body;
    }

    // 1245：骑士名单。u16 round + 8 条 {u8 knight,u8 attack,f32 multiplier,u16 wins,u16 losses,u8 status}。
    public static byte[] Roster(JoustOpening opening)
    {
        var body = new byte[2 + opening.Riders.Length * RosterRecordSize];
        BinaryPrimitives.WriteUInt16LittleEndian(body, opening.Round);
        for (int index = 0; index < opening.Riders.Length; index++)
        {
            var rider = opening.Riders[index];
            int offset = 2 + index * RosterRecordSize;
            body[offset] = rider.Id;
            body[offset + 1] = rider.AttackType;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 2), BitConverter.SingleToUInt32Bits(rider.Multiplier));
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset + 6), rider.Wins);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset + 8), rider.Losses);
            body[offset + 10] = rider.Status;
        }
        return body;
    }

    // 1246：奖池。u16 round + u32 本角色下注 + 8 条 {u8 knight,u32 support}。
    public static byte[] Pool(JoustOpening opening, uint personalSupport)
    {
        var body = new byte[6 + opening.Riders.Length * 5];
        BinaryPrimitives.WriteUInt16LittleEndian(body, opening.Round);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), personalSupport);
        for (int index = 0; index < opening.Riders.Length; index++)
        {
            var rider = opening.Riders[index];
            int offset = 6 + index * 5;
            body[offset] = rider.Id;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 1), rider.Support);
        }
        return body;
    }

    // 1247：对阵快照（V231 交接文档口径）：u16 round + u8 stage + 7 条 {winner,winnerAction,loser,loserAction}。
    public static byte[] Match(JoustTournament tournament, byte stage)
    {
        var body = new byte[3 + tournament.Matches.Length * 4];
        BinaryPrimitives.WriteUInt16LittleEndian(body, tournament.Round);
        body[2] = stage;
        for (int index = 0; index < tournament.Matches.Length; index++)
        {
            var match = tournament.Matches[index];
            int offset = 3 + index * 4;
            body[offset] = match.Winner;
            body[offset + 1] = match.WinnerAction;
            body[offset + 2] = match.Loser;
            body[offset + 3] = match.LoserAction;
        }
        return body;
    }

    // 1295 响应（S4A21 同族客户端抓包口径）：u8 成功标志(1) + u32 结果 + 500 条固定战绩 {u16 seq,u8 winner,f32 multiplier}，空位补零。
    public static byte[] HistoryResult(uint result, IReadOnlyList<(ushort Round, byte Winner, float Multiplier)> records)
    {
        var body = new byte[5 + 500 * HistoryRecordSize];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), result);
        int count = Math.Min(records.Count, 500);
        for (int index = 0; index < count; index++)
        {
            var record = records[index];
            int offset = 5 + index * HistoryRecordSize;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset), record.Round);
            body[offset + 2] = record.Winner;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 3), BitConverter.SingleToUInt32Bits(record.Multiplier));
        }
        return body;
    }

    // 1294 响应（S4A21 抓包线序）：{u8 1, u8 0=成功/6=失败, u8 0, u8 0, u8 0}。
    public static byte[] BettingResult(bool success)
    {
        var body = new byte[5];
        body[0] = 1;
        body[1] = success ? (byte)0 : (byte)6;
        return body;
    }

    // 1293 关闭响应（S4A21 抓包线序）：{1, 6, 0, 0, 0}。
    public static byte[] InfoClosedAck() => [1, 6, 0, 0, 0];
}
