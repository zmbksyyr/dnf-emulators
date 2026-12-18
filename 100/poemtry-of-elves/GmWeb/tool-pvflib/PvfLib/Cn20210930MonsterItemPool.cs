using System;

using System.Collections.Immutable;

using System.IO;

using System.Linq;

using System.Runtime.CompilerServices;



namespace PvfLib;



public static class Cn20210930MonsterItemPool

{

	public static ImmutableArray<CnWorldField> BaseFields(CnWorldDocument document)

	{

		ArgumentNullException.ThrowIfNull(document, "document");

		if (document.Source.Profile != PvfArchiveProfile.Cn20210930)

		{

			throw new InvalidDataException("MON pool requires the target resource profile.");

		}

		ImmutableArray<CnWorldField>.Builder builder = ImmutableArray.CreateBuilder<CnWorldField>();

		int num = 0;

		foreach (CnWorldField field in document.Fields)

		{

			if (field.Tag == "[dungeon mode script]")

			{

				num++;

			}

			else if (field.Tag == "[/dungeon mode script]")

			{

				if (num == 0)

				{

					throw A(document, field.ByteOffset, "unmatched dungeon-mode close");

				}

				num--;

			}

			else if (num == 0)

			{

				builder.Add(field);

			}

		}

		if (num != 0)

		{

			throw A(document, document.Source.PayloadBytes, "unclosed dungeon-mode script");

		}

		return builder.ToImmutable();

	}



	public static ImmutableArray<CnMonsterItemPoolEntry> Read(CnWorldDocument document)

	{

		CnWorldField[] array = (from P_0 in BaseFields(document)

			where P_0.Tag == "[item]"

			select P_0).ToArray();

		ImmutableArray<CnMonsterItemPoolEntry>.Builder builder = ImmutableArray.CreateBuilder<CnMonsterItemPoolEntry>();

		long num = 0L;

		CnWorldField[] array2 = array;

		foreach (CnWorldField cnWorldField in array2)

		{

			builder.Clear();

			num = 0L;

			ImmutableArray<CnWorldToken> values = cnWorldField.Values;

			if (values.Length % 2 != 0 || values.Any((CnWorldToken P_0) => P_0.Type != 0))

			{

				throw A(document, cnWorldField.ByteOffset, "item pool requires complete integer pairs");

			}

			for (int num3 = 0; num3 < values.Length; num3 += 2)

			{

				int value = values[num3].Value;

				int value2 = values[num3 + 1].Value;

				if (value <= 0 || value2 < 0)

				{

					throw A(document, values[num3].ByteOffset, "invalid item ID or negative weight");

				}

				num += value2;

				if (num > int.MaxValue)

				{

					throw A(document, values[num3].ByteOffset, "item weight total exceeds RNG range");

				}

				if (value2 > 0)

				{

					builder.Add(new CnMonsterItemPoolEntry(value, value2));

				}

			}

		}

		return builder.ToImmutable();

	}



	private static InvalidDataException A(CnWorldDocument P_0, int P_1, string P_2)

	{

		DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(12, 4);

		defaultInterpolatedStringHandler.AppendLiteral("MON ");

		defaultInterpolatedStringHandler.AppendFormatted(P_0.Source.ResourceId);

		defaultInterpolatedStringHandler.AppendLiteral(" ");

		defaultInterpolatedStringHandler.AppendFormatted(P_0.Source.Path);

		defaultInterpolatedStringHandler.AppendLiteral(" at ");

		defaultInterpolatedStringHandler.AppendFormatted(P_1);

		defaultInterpolatedStringHandler.AppendLiteral(": ");

		defaultInterpolatedStringHandler.AppendFormatted(P_2);

		defaultInterpolatedStringHandler.AppendLiteral(".");

		return new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

	}

}

