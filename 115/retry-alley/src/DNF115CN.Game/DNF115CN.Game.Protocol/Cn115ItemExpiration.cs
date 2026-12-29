using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Game.Protocol;

public static class Cn115ItemExpiration
{
	public const int Offset = 56;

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
