using System.Collections.Concurrent;

namespace Serve100.Game;

/// <summary>
/// Resource SHA256 pins identify the exact PVF build a catalog was verified against.
/// With <c>Resources:StrictContentPins=false</c> a different client build (37.9.13.0)
/// is accepted: a mismatch is reported once per source and the structural parsing that
/// follows each pin still rejects incompatible content.
/// </summary>
public static class ResourcePins
{
    private static readonly ConcurrentDictionary<string,byte> Reported=new(StringComparer.Ordinal);
    public static bool Strict {get;set;}=true;
    public static Action<string>? Report {get;set;}

    public static bool Matches(string? actual,string? expected,string source)
    {
        if(string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase))return true;
        if(Strict||actual is null||expected is null)return false;
        if(Reported.TryAdd(source,0))Report?.Invoke($"ResourcePinRelaxed Source={source} Expected={expected} Actual={actual}");
        return true;
    }
}
