using System.Text.Json;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>命令行子命令：释放本地数据库占用。</summary>
internal static class ReleaseDatabaseCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if(args.Length!=3||args[0]!="--root"||string.IsNullOrWhiteSpace(args[1])||args[2]!="--create-release-database")
            throw new ArgumentException("Use --root <new release directory> --create-release-database");
        string destination=Path.Combine(Path.GetFullPath(args[1]),"runtime","data","next-local.db");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var report=await ReleaseDatabaseSeed.CreateAsync(destination,timeout.Token);
        Console.WriteLine(JsonSerializer.Serialize(report));return 0;
    }
}
