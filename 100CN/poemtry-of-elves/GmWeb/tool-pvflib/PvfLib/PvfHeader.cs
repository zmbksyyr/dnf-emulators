using System.Runtime.InteropServices;

namespace PvfLib;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct PvfHeader
{
	public uint Signature;

	[MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)]
	public byte[] Guid;

	public int FileCount;

	public int Padding;

	public int BodySize;

	public int GroupCount;

	public int HashTableSize;

	public int NameTableSize;
}
