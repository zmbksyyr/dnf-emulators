namespace PvfLib;

public struct HashEntry(int nameOffset, int pathOffset)
{
	public readonly int NameOffset = nameOffset;

	public readonly int PathOffset = pathOffset;
}
