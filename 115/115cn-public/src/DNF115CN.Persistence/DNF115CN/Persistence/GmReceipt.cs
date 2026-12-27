using System.Text.Json;

namespace DNF115CN.Persistence;

public sealed record GmReceipt(bool Replayed, JsonElement Detail);
