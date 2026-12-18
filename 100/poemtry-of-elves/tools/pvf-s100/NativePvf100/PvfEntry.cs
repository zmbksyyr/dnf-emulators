namespace Serve100.GameWorld.NativePvf100;

public readonly struct PvfEntry(int nameOffset, int directoryOffset, int chunk, int dataOffset, int dataSize, int dataType)
{
	public int NameOffset { get; } = nameOffset;

	public int DirectoryOffset { get; } = directoryOffset;

	public int Chunk { get; } = chunk;

	public int DataOffset { get; } = dataOffset;

	public int DataSize { get; } = dataSize;

	public int DataType { get; } = dataType;
}
