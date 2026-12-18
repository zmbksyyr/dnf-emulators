using System;

using System.Runtime.CompilerServices;

using System.Runtime.InteropServices;



namespace PvfLib;



public static class ByteArrayExtensions

{

	[MethodImpl(MethodImplOptions.AggressiveInlining)]

	public static byte[] Slice(this byte[] source, int offset, int length)

	{

		if (source == null)

		{

			throw new ArgumentNullException("source");

		}

		if ((uint)offset > (uint)source.Length)

		{

			throw new ArgumentOutOfRangeException("offset");

		}

		if ((uint)length > (uint)(source.Length - offset))

		{

			throw new ArgumentOutOfRangeException("length");

		}

		byte[] array = new byte[length];

		Buffer.BlockCopy(source, offset, array, 0, length);

		return array;

	}



	[MethodImpl(MethodImplOptions.AggressiveInlining)]

	public unsafe static T ToStruct<T>(this byte[] data) where T : struct

	{

		int num = Marshal.SizeOf<T>();

		if (data.Length < num)

		{

			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(22, 2);

			defaultInterpolatedStringHandler.AppendLiteral("数据长度不足: 需要 ");

			defaultInterpolatedStringHandler.AppendFormatted(num);

			defaultInterpolatedStringHandler.AppendLiteral(" 字节, 实际 ");

			defaultInterpolatedStringHandler.AppendFormatted(data.Length);

			defaultInterpolatedStringHandler.AppendLiteral(" 字节");

			throw new ArgumentException(defaultInterpolatedStringHandler.ToStringAndClear());

		}

		fixed (byte* ptr = data)

		{

			return Marshal.PtrToStructure<T>((nint)ptr);

		}

	}

}

