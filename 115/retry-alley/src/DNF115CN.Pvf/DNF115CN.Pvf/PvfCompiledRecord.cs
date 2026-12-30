namespace DNF115CN.Pvf;

public sealed record PvfCompiledRecord(int Index, int Offset, string Name, uint Flags, long Parent, PvfCompiledCell[] Cells, PvfCompiledReference[] References);
