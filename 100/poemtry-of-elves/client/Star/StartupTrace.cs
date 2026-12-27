using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Star;

// Match the client's early crash frames to this run only. Never persist the
// address map, command line, credentials or unrelated client trace lines.
internal sealed class StartupTrace
{
    private readonly Dictionary<ulong,string> modules = new();
    private readonly DateTime since = DateTime.UtcNow.AddSeconds(-2);
    public void Sample(Process game)
    {
        try
        {
            foreach (ProcessModule m in game.Modules)
            {
                using (m)
                {
                    var key = (ulong)m.BaseAddress;
                    if (!modules.TryGetValue(key,out var name)) modules[key] = m.ModuleName;
                    else if (name != m.ModuleName) modules[key] = "ambiguous";
                }
            }
        }
        catch (Exception) { /* Loader may be changing or the game may have exited. */ }
    }

    public string Describe(string directory, int pid)
    {
        try
        {
            var log = new DirectoryInfo(directory).EnumerateFiles($"*-p{pid}-client.log")
                .Where(f=>f.LastWriteTimeUtc>=since && f.CreationTimeUtc>=since)
                .MaxBy(f=>f.LastWriteTimeUtc);
            if(log==null) return "no-current-log";
            using var stream = log.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            stream.Position = Math.Max(0,stream.Length-65536);
            using var reader = new StreamReader(stream);
            return DescribeFrames(reader.ReadToEnd(),modules);
        }
        catch (Exception) { return "trace-unavailable"; }
    }

    internal static string DescribeFrames(string text,IReadOnlyDictionary<ulong,string> images)
    {
        int start=text.LastIndexOf("NATIVE_EXCEPTION first_chance=true code=0xC0000005",StringComparison.OrdinalIgnoreCase);
        if(start<0)return "no-matching-exception";
        int end=text.IndexOf("NATIVE_EXCEPTION_END",start,StringComparison.Ordinal);
        var trace=text[start..(end<0?text.Length:end)];
        var frames = Regex.Matches(trace,@"(?m)^(fault|frame)\[(\d+)\] address=0x([a-fA-F0-9]{1,16}) module=[^\r\n ]+ base=0x([a-fA-F0-9]{1,16}) rva=0x([a-fA-F0-9]{1,16})");
        var result=new List<string>();
        foreach(Match match in frames.Take(12))
        {
            var g=match.Groups;
            ulong address=Convert.ToUInt64(g[3].Value,16), image=Convert.ToUInt64(g[4].Value,16);
            var name=address==0?"NULL":images.TryGetValue(image,out var n)?n:"unknown";
            result.Add($"{g[1].Value}{g[2].Value}={name}+0x{g[5].Value}");
        }
        return result.Count==0?"no-frames":string.Join(" ",result);
    }
}
