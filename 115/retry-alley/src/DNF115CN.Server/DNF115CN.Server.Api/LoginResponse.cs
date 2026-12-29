using System.Text.Json.Serialization;

namespace DNF115CN.Server.Api;

public sealed record LoginResponse(bool Ok, string Message, string? Token, string? Account, int ChannelPort, string AdvertiseAddress, [property: JsonPropertyName("registered")] bool Registered);
