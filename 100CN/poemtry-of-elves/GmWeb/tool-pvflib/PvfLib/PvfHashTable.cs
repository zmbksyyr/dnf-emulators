using System;

using System.Collections.Generic;



namespace PvfLib;



public sealed class PvfHashTable

{

	private readonly HashEntry[] _entries;



	private readonly int[] _sortedOffsets;



	public int EntryCount { get; }



	public IReadOnlyList<HashEntry> Entries => _entries;



	public IReadOnlyList<int> SortedOffsets => _sortedOffsets;



	private PvfHashTable(int entryCount, HashEntry[] entries, int[] sortedOffsets)

	{

		EntryCount = entryCount;

		_entries = entries;

		_sortedOffsets = sortedOffsets;

	}



	public static PvfHashTable Parse(byte[] decryptedBytes)

	{

		if (decryptedBytes == null || decryptedBytes.Length < 4)

		{

			throw new ArgumentException("HashTable 数据不足");

		}

		int num = 0;

		int num2 = BitConverter.ToInt32(decryptedBytes, num);

		num += 4;

		int num3 = 4 + num2 * 8;

		if (decryptedBytes.Length < num3)

		{

			throw new ArgumentException("HashTable 数据不足以包含全部条目");

		}

		HashEntry[] array = new HashEntry[num2];

		for (int i = 0; i < num2; i++)

		{

			int nameOffset = BitConverter.ToInt32(decryptedBytes, num);

			num += 4;

			int pathOffset = BitConverter.ToInt32(decryptedBytes, num);

			num += 4;

			array[i] = new HashEntry(nameOffset, pathOffset);

		}

		int num4 = 0;

		int[] array2 = Array.Empty<int>();

		if (num + 4 <= decryptedBytes.Length)

		{

			num4 = BitConverter.ToInt32(decryptedBytes, num);

			num += 4;

			if (num4 > 0 && num + num4 * 4 <= decryptedBytes.Length)

			{

				array2 = new int[num4];

				for (int j = 0; j < num4; j++)

				{

					array2[j] = BitConverter.ToInt32(decryptedBytes, num);

					num += 4;

				}

			}

		}

		return new PvfHashTable(num2, array, array2);

	}



	public static PvfHashTable Build(IReadOnlyList<PvfFileItem> fileItems, Func<int, string> resolveString)

	{

		int count = fileItems.Count;

		HashEntry[] array = new HashEntry[count];

		HashSet<int> hashSet = new HashSet<int>();

		for (int i = 0; i < count; i++)

		{

			array[i] = new HashEntry(fileItems[i].NameOffset, fileItems[i].PathOffset);

			hashSet.Add(fileItems[i].NameOffset);

			if (fileItems[i].PathOffset >= 0)

			{

				hashSet.Add(fileItems[i].PathOffset);

			}

		}

		List<int> list = new List<int>(hashSet);

		list.Sort((int P_0, int P_1) =>

		{

			string strA = resolveString(P_0);

			string strB = resolveString(P_1);

			return string.Compare(strA, strB, StringComparison.Ordinal);

		});

		return new PvfHashTable(count, array, list.ToArray());

	}



	public bool ContainsOffset(int offset, Func<int, string> resolveString)

	{

		if (_sortedOffsets.Length == 0)

		{

			return false;

		}

		string strB = resolveString(offset);

		int num = 0;

		int num2 = _sortedOffsets.Length - 1;

		while (num <= num2)

		{

			int num3 = num + (num2 - num) / 2;

			int num4 = string.Compare(resolveString(_sortedOffsets[num3]), strB, StringComparison.Ordinal);

			if (num4 == 0)

			{

				return true;

			}

			if (num4 < 0)

			{

				num = num3 + 1;

			}

			else

			{

				num2 = num3 - 1;

			}

		}

		return false;

	}



	public byte[] ToBytes()

	{

		byte[] array = new byte[4 + EntryCount * 8 + 4 + _sortedOffsets.Length * 4];

		int num = 0;

		A(array, ref num, EntryCount);

		for (int i = 0; i < EntryCount; i++)

		{

			A(array, ref num, _entries[i].NameOffset);

			A(array, ref num, _entries[i].PathOffset);

		}

		A(array, ref num, _sortedOffsets.Length);

		for (int j = 0; j < _sortedOffsets.Length; j++)

		{

			A(array, ref num, _sortedOffsets[j]);

		}

		return array;

	}



	private static void A(byte[] P_0, ref int P_1, int P_2)

	{

		P_0[P_1] = (byte)P_2;

		P_0[P_1 + 1] = (byte)(P_2 >> 8);

		P_0[P_1 + 2] = (byte)(P_2 >> 16);

		P_0[P_1 + 3] = (byte)(P_2 >> 24);

		P_1 += 4;

	}

}

