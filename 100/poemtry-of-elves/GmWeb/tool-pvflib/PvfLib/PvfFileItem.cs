using System.Runtime.InteropServices;

namespace PvfLib;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct PvfFileItem
{
	public int NameOffset;

	public int PathOffset;

	public int ChunkIndex;

	public int DataOffset;

	public int DataSize;

	public int DataType;
}
