namespace DNF115CN.Pvf;

public readonly record struct PvfFileItem(int NameOffset, int PathOffset, int ChunkIndex, int DataOffset, int DataSize, int DataType);
