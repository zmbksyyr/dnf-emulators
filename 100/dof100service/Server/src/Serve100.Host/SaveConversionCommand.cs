using System.Text.Json;
using Serve100.Infrastructure.Storage;
using Serve100.Game;

namespace Serve100.Host;

internal static class SaveConversionCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        if(args.Length!=5 || args[1] is not ("import" or "export"))
            throw new ArgumentException("--convert-save import <players.sqlite3> <Server> <new-folder> | export <next-local.db> <players.sqlite3> <new-folder>");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var report=await NativeSaveConversion.CreateAsync(args[1]=="import",args[2],args[3],args[4],timeout.Token);
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }
}
