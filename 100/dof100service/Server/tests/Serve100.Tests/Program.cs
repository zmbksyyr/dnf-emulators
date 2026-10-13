using System.Diagnostics;
using System.Text.Json;

namespace Serve100.Tests;

internal static class Program
{
    internal static string Root = "";
    internal static string Fixtures => Path.Combine(AppContext.BaseDirectory,"Fixtures");
    internal static string ExternalFixtures = "";
    internal static string Work = "";
    internal static BuildReport Build = null!;
    public static async Task<int> Main(string[] args)
    {
        try
        {
            string? root=null;string suite="basic";bool suiteSeen=false,evidenceSeen=false;
            for(int index=0;index<args.Length;index++)
            {
                string argument=args[index];
                if(argument is not "--root" and not "--suite" and not "--evidence-root" || index+1>=args.Length) throw new ArgumentException("Use --root <directory> [--suite basic|portable|full] [--evidence-root <readonly directory>]");
                string value=args[++index];
                if(argument=="--root") {if(root!=null)throw new ArgumentException("Duplicate --root");root=value;}
                else if(argument=="--suite") {if(suiteSeen)throw new ArgumentException("Duplicate --suite");suiteSeen=true;suite=value;}
                else {if(evidenceSeen)throw new ArgumentException("Duplicate --evidence-root");evidenceSeen=true;ExternalFixtures=Path.GetFullPath(value);}
            }
            if(root==null || suite is not "basic" and not "portable" and not "full")throw new ArgumentException("Use --root <directory> [--suite basic|portable|full]");
            if(evidenceSeen && suite!="full")throw new ArgumentException("External original evidence is an explicit full-suite input");
            if(evidenceSeen && !Directory.Exists(ExternalFixtures))throw new DirectoryNotFoundException("Explicit external evidence directory is missing: "+ExternalFixtures);
            Root=Path.GetFullPath(root);Work=Path.Combine(Root,"artifacts","test-runs",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Work);
            Build=BuildIdentity.Capture();
            var lifecycle=LifecycleTests.Cases();var bats=BatTests.Cases();var configuration=ConfigurationTests.Cases();
            if(suite is "basic" or "portable")
            {
                lifecycle=lifecycle.Where(x=>x.Item1!="PVF actual pinned reader, bounded read and dispose");
                bats=bats.Where(x=>x.Item1 is not "START BAT in spaced directory: actual Generic Host and graceful stop"
                    and not "START BAT explicit counter test mode: separate database and actual reply"
                    and not "START BAT shared boundary test mode: atomic module state and graceful stop"
                    and not "START STOP BAT local PVF override and environment stop path release ports");
            }
            if(suite=="portable")
            {
                bats=[];
                configuration=configuration.Where(x=>x.Item1=="Effective configuration shares server local environment priority and runtime path checks");
            }
            var sqliteBoundary=OperatingSystem.IsWindows() && suite!="portable" ? SqlitePathBoundaryTests.Cases() : [];
            var tests=BuildIdentity.Cases().Concat(ArchitectureTests.Cases()).Concat(ProtocolTests.Cases()).Concat(lifecycle).Concat(TcpTests.Cases()).Concat(CounterTests.Cases()).Concat(LocalEntryTests.Cases())
                .Concat(InputPreflightTests.Cases()).Concat(OperatingSystem.IsWindows() && suite!="portable"?InputPreflightTests.WindowsCases():[])
                .Concat(ClientSourcePackageTests.Cases()).Concat(OperatingSystem.IsWindows() && suite!="portable"?ClientSourcePackageTests.WindowsCases():[])
                .Concat(TownTransitionTests.Cases()).Concat(TownProtocolTests.Cases()).Concat(LocalTownResourceTests.Cases())
                .Concat(GranForestTests.Cases()).Concat(DungeonCombatTests.Cases()).Concat(LocalDungeonSettlementTests.Cases()).Concat(LocalDungeonSelectionReturnTests.Cases()).Concat(GameplayFullFlowTests.Cases()).Concat(LocalWeaponTests.Cases()).Concat(suite=="full"?GranForestTests.FullCases():[])
                .Concat(DungeonDropProtocolTests.Cases()).Concat(DungeonDropTests.Cases()).Concat(DungeonDropResourceTests.Cases()).Concat(DungeonDropIntegrationTests.Cases())
                .Concat(QuestDungeonCompletionTests.Cases()).Concat(LocalDungeonCardRewardCatalogTests.Cases())
                .Concat(QuestCallbackReplayTests.Cases())
                .Concat(DungeonPassiveCombatTests.Cases())
                .Concat(PlayerMailTests.Cases()).Concat(MailboxManagementTests.Cases()).Concat(AssetCarryingTests.Cases())
                .Concat(InventoryExpansionTests.Cases()).Concat(RewardCarryingTests.Cases())
                .Concat(DatabaseMigrationTests.Cases()).Concat(AssetsTests.Cases()).Concat(EquipmentAssetsTests.Cases()).Concat(GameplayAssetsTests.Cases()).Concat(CommerceTests.Cases()).Concat(CommerceIntegrationTests.Cases()).Concat(DungeonCommerceTests.Cases()).Concat(LocalGameplayRulesTests.Cases()).Concat(SpecialAssetsTests.Cases()).Concat(SpecialAssetsIntegrationTests.Cases()).Concat(RevivalMigrationTests.Cases()).Concat(ResourceCacheTests.Cases()).Concat(SharedBoundaryTests.Cases()).Concat(LongTaskTests.Cases()).Concat(PublicationTests.Cases())
                .Concat(ConnectionQuotaTests.Cases()).Concat(CommitDiagnosticTests.Cases()).Concat(DiagnosticsTests.Cases()).Concat(ServerLoggingTests.Cases()).Concat(DiagnosticHostFailureTests.Cases()).Concat(OperatingSystem.IsWindows() && suite!="portable"?DiagnosticLifecycleTests.Cases():[]).Concat(configuration).Concat(bats).Concat(sqliteBoundary)
                .Concat(BoundedLogRetentionTests.Cases()).Concat(BoundedConsoleTests.Cases())
                .Concat(ResourceProfileTests.Cases()).Concat(suite=="full"?LocalEntryHostTests.Cases():[]).Concat(suite=="full"?LocalTownResourceTests.FullCases():[])
                .Concat(evidenceSeen?EvidenceTests.Cases():[]).Concat(evidenceSeen?InputPreflightTests.FullCases():[]).ToArray();
            var results=new List<object>();int failed=0;
            foreach(var (name,run) in tests)
            {
                var watch=Stopwatch.StartNew();string? error=null;
                try { await run().WaitAsync(TimeSpan.FromSeconds(120)); }
                catch(Exception ex) { failed++;error=ex.ToString(); }
                results.Add(new {Name=name,Passed=error==null,Milliseconds=watch.ElapsedMilliseconds,Error=error});
                Console.WriteLine($"{(error==null?"PASS":"FAIL")} {name} ({watch.ElapsedMilliseconds} ms)");
                if(error!=null) Console.Error.WriteLine(error);
            }
            string output=Path.Combine(Root,"artifacts/test-results/latest.json");Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            string report=JsonSerializer.Serialize(new {Time=DateTimeOffset.UtcNow,Suite=suite,Build,ExternalEvidence=evidenceSeen?new {Root=ExternalFixtures,Mode="OriginalReadonly"}:null,
                ProtocolSamples="Independent synthetic public schema vectors; original replay only with explicit external evidence",Total=tests.Length,Passed=tests.Length-failed,Failed=failed,
                Assertions=Check.Assertions,WorkDirectory=Work,ClientUI="NOT_OBSERVED",Results=results},new JsonSerializerOptions {WriteIndented=true});
            await File.WriteAllTextAsync(output,report);
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(output)!,"latest-"+suite+".json"),report);
            await File.WriteAllTextAsync(Path.Combine(Work,"test-report.json"),report); // Keep failures and build identities after later runs replace latest.
            Console.WriteLine($"Tests {tests.Length-failed}/{tests.Length}; assertions {Check.Assertions}; report {output}");
            return failed==0?0:1;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex);return 2; }
    }
}
internal static class Check
{
    public static int Assertions;
    public static void True(bool condition,string message="Assertion failed") {Interlocked.Increment(ref Assertions);if(!condition)throw new InvalidOperationException(message);}
    public static void Equal<T>(T expected,T actual) => True(EqualityComparer<T>.Default.Equals(expected,actual),$"Expected {expected}, got {actual}");
    public static void Bytes(byte[] expected,byte[] actual)=>True(expected.AsSpan().SequenceEqual(actual),"Byte mismatch");
    public static void Throws<T>(Action action) where T:Exception
    { try {action();} catch(T) {Interlocked.Increment(ref Assertions);return;}throw new InvalidOperationException("Expected "+typeof(T).Name); }
    public static async Task ThrowsAsync<T>(Func<Task> action) where T:Exception
    { try {await action();} catch(T) {Interlocked.Increment(ref Assertions);return;}throw new InvalidOperationException("Expected "+typeof(T).Name); }
    public static async Task Eventually(Func<bool> condition,string message="Condition timed out")
    {var watch=Stopwatch.StartNew();while(!condition()){if(watch.Elapsed>TimeSpan.FromSeconds(10))throw new TimeoutException(message);await Task.Delay(10);}True(true);}
}
