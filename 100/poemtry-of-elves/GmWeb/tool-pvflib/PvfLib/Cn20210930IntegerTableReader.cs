using System;

using System.Buffers.Binary;

using System.Collections.Immutable;

using System.IO;

using System.Runtime.CompilerServices;

using System.Security.Cryptography;



namespace PvfLib;



public static class Cn20210930IntegerTableReader

{

	public static Cn20210930IntegerTable Read(PvfArchive archive, string path)

	{

		ArgumentNullException.ThrowIfNull(archive, "archive");

		if (archive.Profile != PvfArchiveProfile.Cn20210930 || !archive.IsReadOnly || archive.HasModifications)

		{

			throw new InvalidOperationException("Explicit unmodified read-only Cn20210930 archive required.");

		}

		ArgumentException.ThrowIfNullOrWhiteSpace(path, "path");

		int num = archive.FindFileIndex(path);

		if (num < 0)

		{

			throw new FileNotFoundException("Required CN integer table is missing.", path);

		}

		if (archive.Files[num].Entry.DataType != 1)

		{

			throw new InvalidDataException("CN integer table must use five-byte script tokens.");

		}

		byte[] fileRawData = archive.GetFileRawData(num);

		if (fileRawData == null)

		{

			throw new InvalidDataException("CN integer table payload is unavailable.");

		}

		ImmutableArray<long> values = ReadPayload(fileRawData);

		return new Cn20210930IntegerTable(path, fileRawData.Length, Convert.ToHexString(SHA256.HashData(fileRawData)), values);

	}



	public static ImmutableArray<long> ReadPayload(ReadOnlySpan<byte> payload)

	{

		if (payload.Length % 5 != 0)

		{

			throw new InvalidDataException("CN integer table ends inside a five-byte token.");

		}

		ImmutableArray<long>.Builder builder = ImmutableArray.CreateBuilder<long>();

		int num = 0;

		while (num < payload.Length)

		{

			byte b = payload[num];

			int num2 = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(num + 1, 4));

			if ((uint)b <= 1u)

			{

				builder.Add(num2);

				num += 5;

				continue;

			}

			if (b == 9)

			{

				if (payload.Length - num < 10 || payload[num + 5] != 9)

				{

					DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(57, 1);

					defaultInterpolatedStringHandler.AppendLiteral("CN type9 at byte ");

					defaultInterpolatedStringHandler.AppendFormatted(num);

					defaultInterpolatedStringHandler.AppendLiteral(" requires a complete second type9 token.");

					throw new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

				}

				uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(num + 6, 4));

				builder.Add(((long)num2 << 32) | num3);

				num += 10;

				continue;

			}

			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler2 = new DefaultInterpolatedStringHandler(50, 2);

			defaultInterpolatedStringHandler2.AppendLiteral("Unsupported CN integer-table token type ");

			defaultInterpolatedStringHandler2.AppendFormatted(b);

			defaultInterpolatedStringHandler2.AppendLiteral(" at byte ");

			defaultInterpolatedStringHandler2.AppendFormatted(num);

			defaultInterpolatedStringHandler2.AppendLiteral(".");

			throw new InvalidDataException(defaultInterpolatedStringHandler2.ToStringAndClear());

		}

		return builder.ToImmutable();

	}

}

