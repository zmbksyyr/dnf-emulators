using System;
using System.Buffers.Binary;
using System.IO;

namespace Serve100.Protocol.Native;

/// <summary>从内嵌二进制资源加载 MISTY1 S 盒与 Blowfish 初始 S 盒。</summary>
internal static class TutorialCipherTables
{
	public static uint[] Misty1S7 { get; } = Load("algo06_misty1_s7.bin", 128);

	public static uint[] Misty1S9 { get; } = Load("algo06_misty1_s9.bin", 512);

	public static uint[] BlowfishInitialSBoxes { get; } = Load("algo07_blowfish_sboxes.bin", 1024);

	private static uint[] Load(string name, int count)
	{
		using Stream stream = typeof(TutorialCipherTables).Assembly.GetManifestResourceStream("Serve100.Native." + name) ?? throw new InvalidOperationException("Missing cipher table " + name);
		if (stream.Length != count * 4)
		{
			throw new InvalidDataException("Invalid cipher table length");
		}
		byte[] array = new byte[count * 4];
		stream.ReadExactly(array);
		uint[] array2 = new uint[count];
		for (int i = 0; i < count; i++)
		{
			array2[i] = BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(i * 4));
		}
		return array2;
	}
}
