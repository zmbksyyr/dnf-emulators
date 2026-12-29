using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Wire format for event 2966 (艾娜的奇迹加速特训营 / BoostUpPass).
/// Verified against CN 56.0.21.0 client handlers:
/// - N2817 (0xb01): sub_140bc2f90 reads 52 bytes (0x34) into BoostUpPassEvent+0x58
/// - C680 (0x2a8): event 2966 (0xb96) login reward (0, tier), level reward (1, tier, level), claim all (1, 0, -1)
/// - C681 (0x2a9): event 2966 (0xb96) splash/guide bitmask (1, mask)
/// - S680/S681: any reply invokes sub_140bc3ff0 to clear the client in-flight lock (+0xb9).
/// </summary>
public static class BoostUpPassCn115
{
	public const int EventId = 2966;

	public const ushort StateNotification = 2817;

	public const int MaxLevel = 20;

	public const int RawStateLength = 52;

	public static byte[] BuildState(
		ushort exp,
		byte level,
		bool paid,
		bool freeLoginClaimed,
		bool paidLoginClaimed,
		uint freeLevelsMask,
		uint paidLevelsMask,
		byte guideMask)
	{
		byte[] body = new byte[ActivityEventCn115.Align(RawStateLength, 16)];
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0, 2), exp);
		body[2] = Math.Min(level, (byte)MaxLevel);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(3, 4), paid ? 1 : 0);
		body[7] = freeLoginClaimed ? (byte)1 : (byte)0;
		body[8] = paidLoginClaimed ? (byte)1 : (byte)0;
		for (int lv = 1; lv <= MaxLevel; lv++)
		{
			uint bit = 1u << lv;
			if ((freeLevelsMask & bit) != 0u)
			{
				body[9 + lv] = 1;
			}
			if ((paidLevelsMask & bit) != 0u)
			{
				body[30 + lv] = 1;
			}
		}
		body[51] = guideMask;
		return body;
	}
}
