using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class RaidRoomAdmin
{
    internal sealed record Request(long Expires,Guid? Room);
    internal sealed record Room(Guid Id,uint Raid,byte Squad,int Dungeon,int Map,string[] Members);
    internal sealed record Result(string Status,Room[]? Rooms=null,int Accepted=0,int Blocked=0);
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);

    [SupportedOSPlatform("windows")]
    internal static async Task Run(string folder,Func<Request,CancellationToken,Task<Result>> handle,CancellationToken token)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while(await timer.WaitForNextTickAsync(token))
            {
                if(!Directory.Exists(folder))continue;
                try
                {
                    var requests=new DirectoryInfo(folder).EnumerateFiles("request-*.json").Take(8).ToArray();
                    if(requests.Length==0||!PrivateDirectory(folder)||!PrivateDirectory(Path.GetDirectoryName(folder)!))continue;
                    foreach(var item in requests)await Process(item,handle,token);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }

    [SupportedOSPlatform("windows")]
    private static bool PrivateDirectory(string folder)
    {
        var info=new DirectoryInfo(folder);
        if((info.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        var acl=info.GetAccessControl(AccessControlSections.Access);
        if(!acl.AreAccessRulesProtected)return false;
        var allows=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>()
            .Where(rule=>rule.AccessControlType==AccessControlType.Allow).Select(rule=>rule.IdentityReference.Value).ToHashSet();
        return allows.SetEquals(["S-1-5-18","S-1-5-32-544"]);
    }

    private static async Task Process(FileInfo file,Func<Request,CancellationToken,Task<Result>> handle,CancellationToken token)
    {
        if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name).AsSpan(8),"N",out Guid id)||
           (file.Attributes&FileAttributes.ReparsePoint)!=0)return;
        string output=Path.Combine(file.DirectoryName!,"result-"+id.ToString("N")+".json");
        Request? request=null;
        if(file.Length<=512)
        {
            try{request=JsonSerializer.Deserialize<Request>(await File.ReadAllTextAsync(file.FullName,token),Json);}
            catch(JsonException){}
        }
        // Consume the request before applying any room effects.
        file.Delete();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(request is null||request.Expires<now||request.Expires>now+35||File.Exists(output))return;
        Result response;
        try{response=await handle(request,token);}
        catch(Exception error)when(error is IOException or InvalidDataException or InvalidOperationException)
        {response=new("operation-interrupted");}
        string pending=output+".pending";
        await File.WriteAllTextAsync(pending,JsonSerializer.Serialize(response,Json),token);
        File.Move(pending,output);
    }
}
