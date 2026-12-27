using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

internal static class Cn110ParadoxNativeFollowupsR1747
{
	internal const ushort CursorOpcode = 2842;

	internal const ushort RegionStatusOpcode = 2840;

	internal const ushort DiscoveryOpcode = 2845;

	internal const ushort HuntRewardOpcode = 2843;

	internal static byte[] InitialRegionStatus()
	{
		return EncodeRelicInfo(0, 0, 0, 0);
	}

	internal static byte[] InitialDiscovery()
	{
		return new byte[12];
	}

	internal static byte[] InitialCursor()
	{
		return EncodeHuntInfo(0u);
	}

	internal static byte[] Discovery(byte area, byte cell)
	{
		return new byte[12]
		{
			1, 0, 0, 0, 0, area, cell, 0, 0, 0,
			0, 0
		};
	}

	internal static byte[] EncodeShortcutRegions(int currentRegion, int bookmark)
	{
		byte[] array = new byte[12];
		if (bookmark >= 0)
		{
			array[0] = 1;
			array[1] = checked((byte)Math.Clamp(currentRegion, 0, 255));
			array[2] = checked((byte)Math.Clamp(bookmark, 0, 255));
		}
		return array;
	}

	internal static byte[] EncodeRelicInfo(byte heldId, byte pendingId)
	{
		return EncodeRelicInfo(heldId, 0, 0, pendingId);
	}

	internal static byte[] EncodeRelicInfo(byte held0, byte held1, byte held2, byte pendingId)
	{
		return new byte[9]
		{
			held0,
			0,
			held1,
			0,
			held2,
			0,
			pendingId,
			0,
			(byte)((pendingId <= 0) ? 4 : 0)
		};
	}

	internal static byte[] EncodeHuntInfo(uint quota)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(0), quota);
		return array;
	}

	internal static byte[] EncodeHuntReward(uint itemId, ushort count)
	{
		byte[] array = new byte[1080];
		for (int i = 0; i < 90; i++)
		{
			array[i * 12] = 4;
		}
		if (itemId != 0 && count > 0)
		{
			array[0] = 0;
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), itemId);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(8), count);
		}
		return array;
	}

	internal static byte[] EncodeInvestigationInfo(byte page, int currentRegion, long clearedMask, System.Collections.Generic.IReadOnlyDictionary<int, (int Preset, long Visible, long Cleared)>? regionHistory = null)
	{
		byte[] array = new byte[211];
		array[0] = 1;
		array[5] = page;
		int num = page * 5;
		for (int i = 0; i < 5; i++)
		{
			int num2 = num + i;
			int num3 = 6 + i * 41;
			array[num3] = checked((byte)Math.Clamp(num2, 0, 255));
			(int Preset, long Visible, long Cleared) hist = default;
			bool hasHist = regionHistory != null && regionHistory.TryGetValue(num2, out hist);
			long visMask = hasHist ? hist.Visible : (num2 == currentRegion ? ((1L << 3) | (1L << 10) | (1L << 17) | (1L << 24) | (1L << 31)) : 0L);
			long clrMask = hasHist ? hist.Cleared : (num2 == currentRegion ? clearedMask : 0L);
			if (num2 < currentRegion)
			{
				array[num3 + 1] = 1;
				if (!hasHist)
				{
					clrMask = (1L << 3) | (1L << 10) | (1L << 17) | (1L << 24) | (1L << 31);
					visMask = clrMask;
				}
			}
			else if (num2 == currentRegion || hasHist)
			{
				int num4 = 0;
				for (int j = 0; j < 5; j++)
				{
					if ((clrMask & (1L << j * 7 + 3)) != 0L)
					{
						num4++;
					}
				}
				array[num3 + 1] = ((num4 > 0) ? ((byte)1) : ((byte)0));
			}
			else
			{
				continue;
			}
			// Populate up to 13 x 3B region cell detail descriptors [area, cell, state(1=visible,2=cleared)].
			int detailSlot = 0;
			for (int a = 0; a < 5 && detailSlot < 13; a++)
			{
				for (int c = 0; c < 7 && detailSlot < 13; c++)
				{
					long bit = 1L << (a * 7 + c);
					byte st = (clrMask & bit) != 0L ? (byte)2 : ((c != 3 && (visMask & bit) != 0L) ? (byte)1 : (byte)0);
					if (st == 0) continue;
					int dOff = num3 + 2 + detailSlot * 3;
					array[dOff] = (byte)a;
					array[dOff + 1] = (byte)c;
					array[dOff + 2] = st;
					detailSlot++;
				}
			}
		}
		return array;
	}
}
