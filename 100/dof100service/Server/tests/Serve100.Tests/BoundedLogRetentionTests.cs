using System.Text;
using System.Text.Json;
using Serve100.Infrastructure.Diagnostics;

namespace Serve100.Tests;

internal static class BoundedLogRetentionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Runtime log pools share exactly 100 MiB and cannot enlarge production quotas", PoolContract);
        yield return ("Runtime log rotation preserves complete latest records and bounds current plus history", Rotation);
        yield return ("Runtime log rotation keeps a reader-pinned generation charged and resumes after release", PinnedGeneration);
        yield return ("Runtime event quota spans old run records, identity and fatal evidence only", HistoricalEvents);
        yield return ("Runtime full event pool frees older runs in bulk instead of rotating every append", FullPoolHeadroom);
        yield return ("Runtime metadata replacement reserves temporary bytes and protects active receipts", MetadataReplacement);
        yield return ("Runtime metadata append rotates complete records and excludes diagnostic exports", MetadataAppend);
        yield return ("Runtime log rejects duplicate pool writers, oversized records and reparse paths", Refusal);
        yield return ("Runtime frame paths share production quota and bounded catalogs refuse excess identities", ProductionFrameBoundary);
        yield return ("Runtime startup maintenance bounds disabled sources without creating synthetic currents", DisabledSourceMaintenance);
    }
    private static string Folder(string name)
    {
        string root=Path.Combine(Program.Work,"bounded-logs-"+name+"-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);return root;
    }
    private static byte[] Record(int id,int padding=20)=>Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {Id=id,Value=new string('x',padding)})+"\n");
    private static string[] Series(string path)=>Directory.GetFiles(Path.GetDirectoryName(path)!,Path.GetFileName(path)+"*.retained")
        .Order(StringComparer.Ordinal).Append(path).Where(File.Exists).ToArray();
    private static long Size(IEnumerable<string> files)=>files.Sum(path=>new FileInfo(path).Length);
    private static byte[] ReadActive(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var bytes=new MemoryStream();stream.CopyTo(bytes);return bytes.ToArray();
    }
    private static int[] Ids(IEnumerable<string> files)=>files.SelectMany(path=>Encoding.UTF8.GetString(ReadActive(path)).Split('\n',StringSplitOptions.RemoveEmptyEntries)).Select(line=>
    {
        using var json=JsonDocument.Parse(line);return json.RootElement.GetProperty("Id").GetInt32();
    }).ToArray();
    private static Task PoolContract()
    {
        string[] pools=["frames","events","packets","stdout","stderr","viewer","metadata"];
        Check.Equal(100L*1024*1024,pools.Sum(BoundedLogFile.QuotaBytes)+BoundedLogFile.LauncherQuotaBytes);Check.Equal(100L*1024*1024,BoundedLogFile.TotalQuotaBytes);
        string root=Folder("contract"),path=Path.Combine(root,"frames.jsonl");
        Check.Throws<ArgumentOutOfRangeException>(()=>new BoundedLogFile(root,path,"frames",BoundedLogFile.QuotaBytes("frames")+1));
        Check.Throws<ArgumentException>(()=>BoundedLogFile.QuotaBytes("unknown"));return Task.CompletedTask;
    }
    private static Task Rotation()
    {
        string root=Folder("rotation"),path=Path.Combine(root,"runtime/logs/frames.jsonl");const long quota=256;
        using(var output=new BoundedLogFile(root,path,"frames",quota))
        {
            for(int id=0;id<14;id++)
            {
                output.AppendRecord(Record(id));output.Flush();
                Check.True(Size(Series(path))<=quota,"Current and every retained generation must share the byte quota");
                int[] rows=Ids(Series(path));Check.Equal(id,rows[^1]);
                Check.True(rows.SequenceEqual(Enumerable.Range(rows[0],rows.Length)),"Rotation must preserve whole ordered records");
            }
        }
        int[] before=Ids(Series(path));
        using(var reopened=new BoundedLogFile(root,path,"frames",quota))
        {reopened.AppendRecord(Record(14));reopened.Flush();}
        int[] retained=Ids(Series(path));Check.Equal(14,retained[^1]);Check.True(retained.Contains(before[^1]));Check.True(Size(Series(path))<=quota);
        // One complete record may be larger than a normal half-pool segment, without cutting its payload.
        byte[] large=Record(15,170);Check.True(large.Length>quota/2 && large.Length<=quota);
        using(var output=new BoundedLogFile(root,path,"frames",quota)){output.AppendRecord(large);output.Flush();}
        Check.True(Size(Series(path))<=quota);Check.Equal(15,Ids(Series(path))[^1]);Check.Bytes(large,File.ReadAllBytes(path));
        string interrupted=Path.Combine(Folder("interrupted"),"frames.jsonl");
        byte[] partial=Encoding.UTF8.GetBytes("{\"Source\":\"Interrupted");File.WriteAllBytes(interrupted,partial);
        using(var output=BoundedLogFile.OpenStandalone(interrupted,quota))
        {output.AppendRecord(Record(16));output.Flush();}
        Check.Equal(16,Ids([interrupted]).Single());
        Check.Bytes(partial,File.ReadAllBytes(Series(interrupted).Single(file=>file!=interrupted)));
        return Task.CompletedTask;
    }
    private static Task PinnedGeneration()
    {
        if(!OperatingSystem.IsWindows())return Task.CompletedTask;
        string root=Folder("pinned"),path=Path.Combine(root,"runtime/logs/frames.jsonl");const long quota=256;
        using var output=new BoundedLogFile(root,path,"frames",quota);
        output.AppendRecord(Record(1,60));output.AppendRecord(Record(2,60));output.Flush();
        string archive=Series(path).Single(file=>file!=path);
        using(var reader=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        {
            // First hit the half-pool rotation, then hit the full-pool headroom prune as well.
            for(int id=3;id<=7;id++)
            {
                output.AppendRecord(Record(id,id==3?60:100));output.Flush();
                Check.True(Series(path).SequenceEqual([archive,path]));
                Check.True(Ids(Series(path)).SequenceEqual([1,id]));
                Check.Equal(Size(Series(path)),output.RetainedBytes);Check.True(output.RetainedBytes<=quota);
            }
            // A single large record and the pinned file cannot fit even with an empty current file.
            Check.Throws<IOException>(()=>output.AppendRecord(Record(8,170)));
            Check.Bytes(Record(1,60),ReadActive(archive));Check.True(Size(Series(path))<=quota);
            output.AppendRecord(Record(9,100));output.Flush();
        }
        output.AppendRecord(Record(10,60));output.Flush();
        Check.True(!File.Exists(archive));Check.True(Ids(Series(path)).SequenceEqual([9,10]));
        Check.Equal(Size(Series(path)),output.RetainedBytes);Check.True(output.RetainedBytes<=quota);
        return Task.CompletedTask;
    }
    private static Task HistoricalEvents()
    {
        string root=Folder("history");const long quota=256;
        string oldRun=Path.Combine(root,"runtime/logs/server",Guid.NewGuid().ToString("N")),currentRun=Path.Combine(root,"runtime/logs/server",Guid.NewGuid().ToString("N"));
        string oldEvents=Path.Combine(oldRun,"events.jsonl"),current=Path.Combine(currentRun,"events.jsonl");
        using(var output=new BoundedLogFile(root,oldEvents,"events",quota))
        {
            output.WriteNewFile(Path.Combine(oldRun,"run.json"),Encoding.UTF8.GetBytes("{\"Source\":\"SyntheticOld\"}"));
            output.AppendRecord(Record(0,90));output.Flush();
        }
        string unrelated=Path.Combine(oldRun,"player.db");File.WriteAllText(unrelated,"unrelated fixture state");
        File.WriteAllText(Path.Combine(oldRun,"unknown.json"),"{\"DoNotDelete\":true}");
        using(var output=new BoundedLogFile(root,current,"events",quota))
        {
            output.WriteNewFile(Path.Combine(currentRun,"run.json"),Encoding.UTF8.GetBytes("{\"Source\":\"SyntheticNew\"}"));
            output.AppendRecord(Record(1,90));output.Flush();
            string fatal=Path.Combine(currentRun,"fatal-20261014T0102030000000-"+Guid.NewGuid().ToString("N")+".json");
            output.WriteNewFile(fatal,Encoding.UTF8.GetBytes("{\"Origin\":\"SyntheticFailure\"}"));
            Check.True(output.RetainedBytes<=quota);using var json=JsonDocument.Parse(File.ReadAllText(fatal));Check.Equal("SyntheticFailure",json.RootElement.GetProperty("Origin").GetString());
        }
        string[] managed=Directory.GetFiles(Path.Combine(root,"runtime/logs/server"),"*",SearchOption.AllDirectories)
            .Where(file=>Path.GetFileName(file)=="events.jsonl" || file.EndsWith(".retained",StringComparison.Ordinal) || Path.GetFileName(file)=="run.json" || Path.GetFileName(file).StartsWith("fatal-",StringComparison.Ordinal)).ToArray();
        Check.True(Size(managed)<=quota);Check.Equal("unrelated fixture state",File.ReadAllText(unrelated));
        Check.True(File.Exists(Path.Combine(oldRun,"unknown.json")));return Task.CompletedTask;
    }
    private static Task FullPoolHeadroom()
    {
        string root=Folder("full-pool");const long quota=4096;
        for(int run=0;run<48;run++)
        {
            string old=Path.Combine(root,"runtime/logs/server",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(old);
            File.WriteAllBytes(Path.Combine(old,"events.jsonl"),Record(1000+run,60));
            File.SetLastWriteTimeUtc(Path.Combine(old,"events.jsonl"),DateTime.UtcNow.AddMinutes(run-100));
        }
        string current=Path.Combine(root,"runtime/logs/server",Guid.NewGuid().ToString("N"),"events.jsonl");
        using(var output=new BoundedLogFile(root,current,"events",quota))
        {
            Check.True(output.RetainedBytes>quota-300,"Fixture must start with an almost full pool");
            for(int id=0;id<20;id++){output.AppendRecord(Record(id,40));output.Flush();Check.True(output.RetainedBytes<=quota);}
        }
        // Twenty appends after one bulk prune must land in the same current file, not one rotated generation each.
        Check.True(Ids([current]).SequenceEqual(Enumerable.Range(0,20)),"A full pool must not rotate the current file on every append");
        Check.True(!Directory.GetFiles(Path.GetDirectoryName(current)!,"*.retained").Any());
        return Task.CompletedTask;
    }
    private static Task MetadataReplacement()
    {
        string root=Folder("metadata-replace"),directory=Path.Combine(root,"runtime/logs/captures",Guid.NewGuid().ToString("N"));
        string status=Path.Combine(directory,"status.json"),session=Path.Combine(directory,"session.json");
        byte[] original=Encoding.UTF8.GetBytes("{\"State\":\"Ready\",\"Padding\":\""+new string('x',30)+"\"}");
        BoundedLogFile.WriteMetadata(root,status,original,false,[status,session],128);
        byte[] update=Encoding.UTF8.GetBytes("{\"State\":\"Stopped\"}");
        BoundedLogFile.WriteMetadata(root,status,update,false,[status,session],128);Check.Bytes(update,File.ReadAllBytes(status));
        byte[] tooLarge=Encoding.UTF8.GetBytes("{\"Padding\":\""+new string('x',100)+"\"}");Check.True(tooLarge.Length<=128 && tooLarge.Length+update.Length>128);
        Check.Throws<IOException>(()=>BoundedLogFile.WriteMetadata(root,status,tooLarge,false,[status,session],128));Check.Bytes(update,File.ReadAllBytes(status));
        Check.True(!Directory.GetFiles(directory,"*.pending-*").Any());
        Check.Throws<InvalidOperationException>(()=>BoundedLogFile.WriteMetadata(root,Path.Combine(root,"player.db"),update,false,[],128));return Task.CompletedTask;
    }
    private static Task MetadataAppend()
    {
        string root=Folder("metadata-append"),directory=Path.Combine(root,"runtime/diagnostics/sessions",Guid.NewGuid().ToString("N"));
        string monitor=Path.Combine(directory,"monitor.jsonl"),session=Path.Combine(directory,"session.json");
        BoundedLogFile.WriteMetadata(root,session,Encoding.UTF8.GetBytes("{\"Current\":true}"),false,[session],256);
        string export=Path.Combine(root,"runtime/diagnostics","capture-Synthetic");Directory.CreateDirectory(export);
        string evidence=Path.Combine(export,"frames.jsonl");byte[] original=Record(999,500);File.WriteAllBytes(evidence,original);
        for(int id=0;id<12;id++)
        {
            BoundedLogFile.WriteMetadata(root,monitor,Record(id),true,[session],256);
            Check.True(Size(Series(monitor).Append(session))<=256);Check.Equal(id,Ids(Series(monitor))[^1]);
        }
        Check.Bytes(original,File.ReadAllBytes(evidence));Check.True(File.Exists(session));return Task.CompletedTask;
    }
    private static Task Refusal()
    {
        string root=Folder("refusal"),path=Path.Combine(root,"runtime/logs/frames.jsonl");
        using(var output=new BoundedLogFile(root,path,"frames",128))
        {
            Check.Throws<IOException>(()=>new BoundedLogFile(root,path,"frames",128));
            output.AppendRecord(Record(1));output.Flush();byte[] before=ReadActive(path);
            Check.Throws<IOException>(()=>output.AppendRecord(Record(2,300)));Check.Bytes(before,ReadActive(path));
            Check.Throws<ArgumentException>(()=>output.AppendRecord(Encoding.UTF8.GetBytes("incomplete")));Check.Bytes(before,ReadActive(path));
        }
        using(var reopened=new BoundedLogFile(root,path,"frames",128))reopened.AppendRecord(Record(2));
        string outside=Folder("outside"),link=Path.Combine(root,"linked");Directory.CreateSymbolicLink(link,outside);
        try
        {
            Check.Throws<InvalidOperationException>(()=>new BoundedLogFile(root,Path.Combine(link,"frames.jsonl"),"frames",128));
            Check.True(!Directory.EnumerateFileSystemEntries(outside).Any());
        }
        finally
        {
            Check.True(Path.GetFullPath(link).StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
            Check.True((File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0);Directory.Delete(link);
        }
        return Task.CompletedTask;
    }
    private static Task ProductionFrameBoundary()
    {
        string root=Folder("frame-boundary");
        foreach(string relative in new[]{"runtime/data/players.jsonl","runtime/logs/source.cs","runtime/logs/Script.pvf","src/frames.jsonl"})
            Check.Throws<InvalidOperationException>(()=>new BoundedLogFile(root,Path.Combine(root,relative),"frames",256));
        Check.Throws<InvalidOperationException>(()=>BoundedLogFile.OpenStandalone(Path.Combine(root,"data","frames.jsonl"),256));
        string first=Path.Combine(root,"runtime/logs/first.jsonl"),second=Path.Combine(root,"runtime/logs/second.jsonl");
        using(var output=new BoundedLogFile(root,first,"frames",256))output.AppendRecord(Record(1,150));
        using(var output=new BoundedLogFile(root,second,"frames",256)){output.AppendRecord(Record(2,150));output.Flush();Check.True(output.RetainedBytes<=256);}
        Check.True(!File.Exists(first));Check.Equal(2,Ids([second]).Single());
        string manyRoot=Folder("catalog"),logs=Path.Combine(manyRoot,"runtime/logs");Directory.CreateDirectory(logs);
        for(int index=0;index<=BoundedLogFile.MaximumCatalogEntries;index++)File.WriteAllBytes(Path.Combine(logs,index.ToString("D5")+".jsonl"),[]);
        try
        {
            Check.Throws<IOException>(()=>new BoundedLogFile(manyRoot,Path.Combine(logs,"current.jsonl"),"frames",256));
            Check.Equal(BoundedLogFile.MaximumCatalogEntries+1,Directory.GetFiles(logs,"*.jsonl").Length);
        }
        finally
        {
            foreach(string path in Directory.GetFiles(logs,"*.jsonl"))
            {
                Check.True(Path.GetFullPath(path).StartsWith(Path.GetFullPath(logs)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
                Check.True(new FileInfo(path).Length==0 && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0);File.Delete(path);
            }
        }
        return Task.CompletedTask;
    }
    private static Task DisabledSourceMaintenance()
    {
        string root=Folder("disabled-sources"),frames=Path.Combine(root,"runtime/logs/frames.jsonl"),run=Guid.NewGuid().ToString("N");
        string events=Path.Combine(root,"runtime/logs/server",run,"events.jsonl"),capture=Path.Combine(root,"runtime/logs/captures",Guid.NewGuid().ToString("N"));
        string diagnostic=Path.Combine(root,"runtime/diagnostics/sessions",run);Directory.CreateDirectory(diagnostic);
        string session=Path.Combine(diagnostic,"session.json"),status=Path.Combine(diagnostic,"status.json");
        void Existing(string path,byte[] bytes){Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,bytes);}
        foreach(string path in new[]{frames,events,Path.Combine(capture,"packets.log"),Path.Combine(capture,"viewer.log"),
            Path.Combine(root,"runtime/local-server.stdout.log"),Path.Combine(root,"runtime/local-server.stderr.log")})Existing(path,Record(1,1000));
        Existing(Path.Combine(diagnostic,"old.json"),Record(2,500));Existing(session,Encoding.UTF8.GetBytes("{\"Active\":true}"));
        Existing(status,Encoding.UTF8.GetBytes("{\"State\":\"Stopped\"}"));
        string launcher=Path.Combine(root,"runtime/client-launch/runtime/logs/client-launcher-latest.log");Existing(launcher,Record(3,100));
        string database=Path.Combine(root,"runtime/data/players.db");Existing(database,Encoding.UTF8.GetBytes("unrelated synthetic database marker"));
        string export=Path.Combine(root,"runtime/diagnostics/capture-Synthetic/frames.jsonl");Existing(export,Record(4,500));byte[] exportBefore=File.ReadAllBytes(export);
        BoundedLogFile.MaintainRuntimeHistory(root,frames,[session,status],65536);
        foreach(string path in new[]{frames,events,Path.Combine(capture,"packets.log"),Path.Combine(capture,"viewer.log"),
            Path.Combine(root,"runtime/local-server.stdout.log"),Path.Combine(root,"runtime/local-server.stderr.log"),launcher})Check.True(!File.Exists(path));
        Check.True(File.Exists(session) && File.Exists(status));Check.True(!File.Exists(Path.Combine(diagnostic,"old.json")));
        Check.Equal("unrelated synthetic database marker",File.ReadAllText(database));Check.Bytes(exportBefore,File.ReadAllBytes(export));
        using(var output=new BoundedLogFile(root,frames,"frames",256))
            Check.Throws<IOException>(()=>BoundedLogFile.MaintainRuntimeHistory(root,frames,[session,status],65536));
        string empty=Folder("empty-maintenance"),missing=Path.Combine(empty,"runtime/logs/frames.jsonl");
        BoundedLogFile.MaintainRuntimeHistory(empty,missing,[],65536);
        Check.True(!File.Exists(missing));Check.True(!Directory.Exists(Path.Combine(empty,"runtime/logs/server")) && !Directory.Exists(Path.Combine(empty,"runtime/logs/captures")));
        return Task.CompletedTask;
    }
}
