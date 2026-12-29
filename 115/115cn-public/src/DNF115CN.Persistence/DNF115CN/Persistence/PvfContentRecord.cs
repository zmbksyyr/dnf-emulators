using System.Text.Json;

namespace DNF115CN.Persistence;

public sealed record PvfContentRecord(long Id, string Path, string Sha256, JsonElement Sections, JsonElement Tokens);
