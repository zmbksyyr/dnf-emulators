namespace DNF115CN.Pvf;

public sealed record PvfCompiledCell(uint Tag, double? Number = null, byte? Byte = null, string? Text = null, uint? Index = null, byte[]? Opaque = null);
