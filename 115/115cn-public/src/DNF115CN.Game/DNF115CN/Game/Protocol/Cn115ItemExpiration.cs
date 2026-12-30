using System;
using System.Buffers.Binary;
using System.IO;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115ItemExpiration
{
	public const int Offset = InventoryStackCompatibility.ExpirationOffset;

	public static bool IsExpired(ReadOnlySpan<byte> state, DateTime? fixedDate, DateTimeOffset now, bool permanent)
	{
		if (permanent)
		{
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(state.Slice(56));
		bool flag = ((num == 0 || num == uint.MaxValue) ? true : false);
		if (flag || num > now.ToUnixTimeSeconds())
		{
			if (fixedDate.HasValue)
			{
				DateTime valueOrDefault = fixedDate.GetValueOrDefault();
				return now.ToOffset(TimeSpan.FromHours(8)).DateTime >= valueOrDefault;
			}
			return false;
		}
		return true;
	}

	public static bool Clear(Span<byte> state)
	{
		if (state.Length != 212)
		{
			throw new InvalidDataException("Invalid inventory row size");
		}
		if (BinaryPrimitives.ReadUInt32LittleEndian(state.Slice(56)) == 0)
		{
			return false;
		}
		state.Slice(56, 4).Clear();
		return true;
	}

	/// <summary>
	/// 客户端对带 [expiration date] 的道具按脚本里的绝对日期判过期，实例里写 0 也照样显示"已超过使用期限"。
	/// 2037-12-31 00:00 UTC：仍在客户端的有符号秒范围内，够用到任何礼包下架之后。
	/// </summary>
	public const uint PermanentUntil = InventoryStackCompatibility.PermanentUntil;

	// Old saves already use 2037-01-01. Preserve that marker byte for byte; the
	// CN56 client treats zero on PVF-dated stacks as expired even in permanent mode.
	public const uint LegacyPermanentUntil = InventoryStackCompatibility.LegacyPermanentUntil;

	public static bool MarkPermanent(Span<byte> state, bool dated)
	{
		if (state.Length != 212) throw new InvalidDataException("Invalid inventory row size");
		uint value = BinaryPrimitives.ReadUInt32LittleEndian(state.Slice(Offset));
		if (value == LegacyPermanentUntil || (value == 0 && !dated)) return false;
		return Extend(state, PermanentUntil);
	}

	/// <summary>把实例到期改写成远期；已经比目标更晚的保持原样。</summary>
	public static bool Extend(Span<byte> state, uint until)
	{
		if (state.Length != 212)
		{
			throw new InvalidDataException("Invalid inventory row size");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(state.Slice(56));
		if (num != 0 && num >= until)
		{
			return false;
		}
		BinaryPrimitives.WriteUInt32LittleEndian(state.Slice(56), until);
		return true;
	}

	public static DateTime NextMonthlyDeletion(DateTime local)
	{
		DateTime dateTime = new DateTime(local.Year, local.Month, 1, 6, 0, 0, DateTimeKind.Unspecified);
		if (!(local < dateTime))
		{
			return dateTime.AddMonths(1);
		}
		return dateTime;
	}

	public static bool FillMissing(Span<byte> state, DateTime? localExpiration)
	{
		if (state.Length != 212)
		{
			throw new InvalidDataException("Invalid inventory row size");
		}
		if (!localExpiration.HasValue || BinaryPrimitives.ReadUInt32LittleEndian(state.Slice(56)) != 0)
		{
			return false;
		}
		long num = new DateTimeOffset(DateTime.SpecifyKind(localExpiration.Value, DateTimeKind.Unspecified), TimeSpan.FromHours(8)).ToUnixTimeSeconds();
		if (num <= 0 || num >= int.MaxValue)
		{
			throw new InvalidDataException("Fixed expiration is outside the client's signed timestamp range");
		}
		BinaryPrimitives.WriteUInt32LittleEndian(state.Slice(56), (uint)num);
		return true;
	}
}
