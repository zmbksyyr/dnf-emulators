using System.Text.Json;

namespace Serve100.Tests;

internal sealed record TestCase(string Group,string Name,Func<Task> Run,bool Smoke=false)
{
    internal string Id=>Group+"::"+Name;
}

internal sealed class TestOptions
{
    internal const string Usage="Use --root <directory> [--suite basic|portable|full] [--group <module or test class>] [--case <name substring>] [--rerun-failed <report.json>] [--list] [--all] [--evidence-root <readonly directory>]";
    internal string Root="",Suite="basic";
    internal string? EvidenceRoot,FailedReport;
    internal bool SuiteSeen,List,All;
    internal List<string> Groups=[];
    internal List<string> Cases=[];
    internal bool HasFilters=>Groups.Count!=0||Cases.Count!=0||FailedReport!=null;
    internal bool DefaultSmoke=>!List&&!All&&!SuiteSeen&&!HasFilters;
    internal bool IsFiltered=>HasFilters||DefaultSmoke;

    internal static TestOptions Parse(string[] args)
    {
        var options=new TestOptions();bool rootSeen=false;
        for(int index=0;index<args.Length;index++)
        {
            string argument=args[index];
            if(argument is "--list" or "--all")
            {
                if(argument=="--list"){if(options.List)throw new ArgumentException("Duplicate --list");options.List=true;}
                else{if(options.All)throw new ArgumentException("Duplicate --all");options.All=true;}
                continue;
            }
            if(argument is not "--root" and not "--suite" and not "--group" and not "--case" and not "--rerun-failed" and not "--evidence-root"
                || index+1>=args.Length||args[index+1].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException(Usage);
            string value=args[++index];if(string.IsNullOrWhiteSpace(value))throw new ArgumentException("Empty value for "+argument);
            switch(argument)
            {
                case "--root":if(rootSeen)throw new ArgumentException("Duplicate --root");rootSeen=true;options.Root=value;break;
                case "--suite":if(options.SuiteSeen)throw new ArgumentException("Duplicate --suite");options.SuiteSeen=true;options.Suite=value;break;
                case "--group":
                    var groups=value.Split(',');if(groups.Any(string.IsNullOrWhiteSpace))throw new ArgumentException("Empty test group");
                    options.Groups.AddRange(groups.Select(group=>group.Trim()));break;
                case "--case":options.Cases.Add(value);break;
                case "--rerun-failed":if(options.FailedReport!=null)throw new ArgumentException("Duplicate --rerun-failed");options.FailedReport=value;break;
                case "--evidence-root":if(options.EvidenceRoot!=null)throw new ArgumentException("Duplicate --evidence-root");options.EvidenceRoot=value;break;
            }
        }
        if(!rootSeen||options.Suite is not "basic" and not "portable" and not "full")throw new ArgumentException(Usage);
        if(options.EvidenceRoot!=null&&options.Suite!="full")throw new ArgumentException("External original evidence is an explicit full-suite input");
        if(options.All&&options.HasFilters)throw new ArgumentException("--all cannot be combined with test filters");
        return options;
    }
}

internal static class TestSelection
{
    internal static readonly IReadOnlyDictionary<string,string[]> Aliases=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["test-tools"]=["BuildIdentity","TestSelectionTests"],
        ["protocol"]=["ProtocolTests","TownProtocolTests","DungeonDropProtocolTests"],
        ["framework"]=["ArchitectureTests","LifecycleTests","TcpTests","CounterTests","SharedBoundaryTests","LongTaskTests","PublicationTests","ConnectionQuotaTests"],
        ["entry"]=["LocalEntryTests","LocalChannelTests","InputPreflightTests","LocalEntryHostTests","ConfigurationTests"],
        ["client-tools"]=["ClientSourcePackageTests","InputPreflightTests"],
        ["town"]=["TownTransitionTests","TownProtocolTests","LocalTownResourceTests"],
        ["quests"]=["QuestDungeonCompletionTests","QuestCallbackReplayTests","QuestCinematicTests","LocalGameplayRulesTests"],
        ["dungeon"]=["GranForestTests","DungeonCombatTests","LocalDungeonSettlementTests","LocalDungeonSelectionReturnTests","DungeonDropProtocolTests","DungeonDropTests","DungeonDropResourceTests","DungeonDropIntegrationTests","LocalDungeonCardRewardCatalogTests","DungeonPassiveCombatTests","RevivalMigrationTests"],
        ["assets"]=["AssetsTests","EquipmentAssetsTests","GameplayAssetsTests","SharedMaterialStorageTests","SharedMaterialRulesTests","SharedMaterialSourcesTests","SharedMaterialResourceTests","EmblemResourceTests","EmblemPurchaseTests","AssetCarryingTests","GoldExpansionTests","InventoryExpansionTests","RewardCarryingTests","LocalWeaponTests","SpecialAssetsTests","SpecialAssetsIntegrationTests"],
        ["commerce"]=["CommerceTests","CommerceIntegrationTests","DungeonCommerceTests","WestCoastSaleTests","TownCommerceTests"],
        ["potions"]=["PotionTests"],
        ["repair"]=["EquipmentRepairTests"],
        ["mail"]=["PlayerMailTests","MailboxManagementTests"],
        ["fate"]=["CommonInventoryTests","FateBoxProtocolTests","FateBoxTests","FateExchangeGameTests","FateExchangeProtocolTests",
            "FateExchangeResourceTests","FateExchangeStorageTests","FateExchangeTcpTests","FateHostTests","FateIntroductionTests",
            "FateProtocolTests","FateResourceTests","FateRewardBoxGameTests","FateRewardBoxResourceTests","FateRewardBoxTcpTests",
            "FateRulesTests","FateStorageTests","FateStoryCloseTests","WeaponQualificationTests"],
        ["storage"]=["StoreWriteQueueTests","StoreConnectionReuseTests","DatabaseMigrationTests","SqlitePathBoundaryTests","CommitDiagnosticTests","SharedBoundaryTests","RevivalMigrationTests"],
        ["resources"]=["ResourceCacheTests","ResourceProfileTests","LocalTownResourceTests","DungeonDropResourceTests","InputPreflightTests"],
        ["logging"]=["DiagnosticsTests","ServerLoggingTests","DiagnosticHostFailureTests","BoundedLogRetentionTests","BoundedConsoleTests","CommitDiagnosticTests"],
        ["diagnostics"]=["DiagnosticLifecycleTests","DiagnosticsTests","ServerLoggingTests","DiagnosticHostFailureTests","BoundedLogRetentionTests","BoundedConsoleTests"],
        ["flow"]=["GameplayFullFlowTests"],
        ["bats"]=["BatTests"],
        ["evidence"]=["EvidenceTests"]
    };

    internal static IReadOnlyList<TestCase> Select(IReadOnlyList<TestCase> catalog,TestOptions options)
    {
        if(catalog.Select(test=>test.Id).Distinct(StringComparer.Ordinal).Count()!=catalog.Count)
            throw new InvalidOperationException("Duplicate test identity in the registered catalog");
        var classNames=catalog.Select(test=>test.Group).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string group in options.Groups)
            if(!group.Equals("smoke",StringComparison.OrdinalIgnoreCase)&&!Aliases.ContainsKey(group)&&!classNames.Contains(group))
                throw new ArgumentException("Unknown test group or group unavailable in this suite: "+group);
        IEnumerable<TestCase> selected=catalog;
        if(options.DefaultSmoke)selected=selected.Where(test=>test.Smoke);
        if(options.Groups.Count!=0)selected=selected.Where(test=>options.Groups.Any(group=>MatchesGroup(test,group)));
        if(options.Cases.Count!=0)selected=selected.Where(test=>options.Cases.Any(name=>test.Name.Contains(name,StringComparison.OrdinalIgnoreCase)||test.Id.Contains(name,StringComparison.OrdinalIgnoreCase)));
        if(options.FailedReport!=null)
        {
            var failures=ReadFailures(options.FailedReport,catalog);
            selected=selected.Where(test=>failures.Contains(test.Id));
        }
        var result=selected.ToArray();
        if(result.Length==0)throw new ArgumentException("No tests match the selection; use --list to inspect available cases");
        return result;
    }

    private static bool MatchesGroup(TestCase test,string group)=>group.Equals("smoke",StringComparison.OrdinalIgnoreCase)?test.Smoke
        :test.Group.Equals(group,StringComparison.OrdinalIgnoreCase)||Aliases.TryGetValue(group,out var classes)&&classes.Contains(test.Group,StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> ReadFailures(string path,IReadOnlyList<TestCase> catalog)
    {
        using var document=JsonDocument.Parse(File.ReadAllText(path));
        var result=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in document.RootElement.GetProperty("Results").EnumerateArray())
        {
            if(row.GetProperty("Passed").GetBoolean())continue;
            string? id=row.TryGetProperty("Id",out var identity)?identity.GetString():null;
            string? name=row.GetProperty("Name").GetString();
            var matches=catalog.Where(test=>id!=null?test.Id==id:test.Name==name).ToArray();
            if(matches.Length!=1)throw new ArgumentException("Failed case is missing or ambiguous in this suite: "+(id??name));
            result.Add(matches[0].Id);
        }
        if(result.Count==0)throw new ArgumentException("The supplied report has no failed cases");
        return result;
    }
}
