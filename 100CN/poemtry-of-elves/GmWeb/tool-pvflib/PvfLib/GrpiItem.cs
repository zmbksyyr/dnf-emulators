using System.Runtime.InteropServices;

namespace PvfLib;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct GrpiItem
{
	public int CompressedSize;

	public int OriginalSize;
}
