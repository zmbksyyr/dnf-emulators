using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

public static class Program
{
    private static FileStream? LockPlayers(string path)
    {
        if(!Path.GetFileName(path).Equals("players.sqlite3",StringComparison.OrdinalIgnoreCase))return null;
        var dir=Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(Path.Combine(dir.FullName,"players.s9a1.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read);
    }

    // Ticket login and local play use the same character file. Preserve explicit custom paths.
    internal static string GameDatabase(string configured,bool gameplayEnabled)
    {
        if(!gameplayEnabled||!Path.GetFileName(configured).Equals("next-local.db",StringComparison.OrdinalIgnoreCase))
            return configured;
        return Path.Combine(Path.GetDirectoryName(configured)!,"players.sqlite3");
    }

    public static async Task<int> Main(string[] args)
    {
        var bootstrapClock=System.Diagnostics.Stopwatch.StartNew();
        RuntimeLogging? runtimeLog=null;
        BoundedConsoleTextWriter? boundedOut=null,boundedError=null;
        var originalOut=Console.Out;var originalError=Console.Error;
        UnhandledExceptionEventHandler? fatalHandler=null;
        EventHandler<UnobservedTaskExceptionEventArgs>? unobservedHandler=null;
        try
        {
            if(args is ["--check-gm-copy",var serverPath,var samplePath])
            {
                var sample=Path.GetFullPath(samplePath);
                var serverRoot=Path.GetFullPath(serverPath);
                if(!File.Exists(sample)||Path.GetFileName(sample)!="players.sqlite3"||
                    Path.GetFullPath(Path.Combine(serverRoot,"runtime","data","players.sqlite3")).Equals(sample,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请指定独立的 GM 编辑副本。");
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
                var candidate=SqliteStateStore.OpenPlayers(sample,serverRoot);
                await candidate.InitializeAsync(timeout.Token);
                await candidate.InitializeLocalEntryAsync(timeout.Token);
                await candidate.CheckpointPlayersAsync(timeout.Token);
                Console.WriteLine("PlayersVerified");
                return 0;
            }
            if(args.Length>0&&args[0]=="--snapshot-players")
            {
                if(args.Length!=3)throw new ArgumentException("--snapshot-players <players.sqlite3> <new-directory>");
                NativeSaveConversion.CopyPlayers(args[1],args[2]);
                Console.WriteLine("PlayersSnapshotReady");
                return 0;
            }
            if(args.Length>0&&args[0]=="--prepare-players")
            {
                if(args.Length is <2 or >3)throw new ArgumentException("--prepare-players <Server> [single-account reference]");
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
                string directory=Path.Combine(Path.GetFullPath(args[1]),"runtime","data");
                await SqliteStateStore.CreatePlayersAsync(Path.Combine(directory,"players.sqlite3"),
                    Path.Combine(directory,"next-local.db"),args.Length==3?args[2]:null,timeout.Token);
                Console.WriteLine("PlayersReady");
                return 0;
            }
            if(args.Length>0 && args[0]=="--convert-save")return await SaveConversionCommand.RunAsync(args);
            if(args.Contains("--create-release-database",StringComparer.Ordinal))return await ReleaseDatabaseCommand.RunAsync(args);
            if(args.Contains("--gm-cera",StringComparer.Ordinal))return await LocalGmOperatorService.RunClientAsync(args);
            if(args.Contains("--gm-wallet",StringComparer.Ordinal))return await LocalGmOperatorService.RunWalletClientAsync(args);
            if(args.Contains("--gm-mail",StringComparer.Ordinal))return await LocalGmOperatorService.RunMailClientAsync(args);
            if(args.Contains("--gm-index",StringComparer.Ordinal))return await GmClientIndexCommand.RunAsync(args);
            string root=Directory.GetCurrentDirectory();bool requestStop=false,prepareClient=false,checkInputs=false,boundedConsole=false,gmWeb=false;string? evidenceRoot=null,runId=null;
            for(int i=0;i<args.Length;i++)
            {
                // BAT supplies its own default root; a later explicit root keeps the existing override contract.
                if(args[i]=="--root" && i+1<args.Length)root=Path.GetFullPath(args[++i]);
                else if(args[i]=="--request-stop" && !requestStop)requestStop=true;
                else if(args[i]=="--prepare-client" && !prepareClient)prepareClient=true;
                else if(args[i]=="--check-inputs" && !checkInputs)checkInputs=true;
                else if(args[i]=="--evidence-root" && evidenceRoot==null && i+1<args.Length)evidenceRoot=args[++i];
                else if(args[i]=="--run-id" && runId==null && i+1<args.Length)runId=args[++i];
                else if(args[i]=="--bounded-console" && !boundedConsole)boundedConsole=true;
                else if(args[i]=="--gm-web" && !gmWeb)gmWeb=true;
                else throw new ArgumentException("Supported arguments: [--root <directory>] [--request-stop | --prepare-client | --check-inputs [--evidence-root <readonly directory>]] [--gm-web]");
            }
            if((requestStop?1:0)+(prepareClient?1:0)+(checkInputs?1:0)>1 || evidenceRoot!=null && !checkInputs)
                throw new ArgumentException("Stop, client preparation and input precheck are separate operations; --evidence-root is for --check-inputs only");
            if(runId!=null && (requestStop || prepareClient || checkInputs))throw new ArgumentException("--run-id is for a server run only");
            if(gmWeb && (requestStop || prepareClient || checkInputs))throw new ArgumentException("--gm-web is for a server run only");
            if(boundedConsole && (requestStop || prepareClient || checkInputs))throw new ArgumentException("--bounded-console is for a server run only");
            if(boundedConsole)
            {
                boundedOut=new(root,"stdout");Console.SetOut(boundedOut);
                boundedError=new(root,"stderr");Console.SetError(boundedError);
                Console.WriteLine("=== server launch "+DateTimeOffset.UtcNow.ToString("o")+" ===");
            }
            using var effective=EffectiveConfiguration.Load(root);
            if(checkInputs)
            {
                var report=await InputPreflight.CheckAsync(effective,evidenceRoot);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report));return report.Passed?0:1;
            }
            if(requestStop)
            {
                string stopPath=await effective.RequestStopAsync();
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Outcome="StopRequested",Path=stopPath}));return 0;
            }
            if(prepareClient){await ClientLaunchPreparation.PrepareAsync(effective);return 0;}
            var builder=Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings {ContentRootPath=root,Args=[]});
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddConfiguration(effective.Settings);
            builder.Logging.ClearProviders();builder.Logging.AddJsonConsole(o=> {o.IncludeScopes=true;o.UseUtcTimestamp=true;o.TimestampFormat="yyyy-MM-ddTHH:mm:ss.fffZ";});
            var options=builder.Configuration.GetSection("Server").Get<ServerOptions>() ?? new();options.Validate();
            Serve100.Protocol.ChannelDirectoryPackets.AddressWidth=options.ChannelAddressWidth;
            Serve100.Protocol.ChannelDirectoryPackets.AdvertisedAddress=options.GameChannelAddress;
            Serve100.Protocol.Native.NativeGameCodec.Enabled=options.NativeGameCodec;
            var testModules=builder.Configuration.GetSection("TestModules").Get<TestModuleOptions>() ?? new();testModules.Validate(options);
            var gameplay=builder.Configuration.GetSection("Gameplay").Get<LocalEntryOptions>() ?? new();gameplay.Validate(testModules.CounterEnabled,options);
            // 组队/城镇互见只接原生 codec 的本地账号模式；旧兼容单机路径保持原样。
            var partyOptions=builder.Configuration.GetSection("Party").Get<LocalPartyOptions>() ?? new();
            bool partyEnabled=partyOptions.Enabled&&gameplay.LocalAccountEnabled&&options.NativeGameCodec;
            if(partyEnabled)partyOptions.Validate(options);
            Serve100.Game.ResourcePins.Strict=builder.Configuration.GetValue("Resources:StrictContentPins",true);
            Serve100.Game.ResourcePins.Report=message=>Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Kind="ResourcePinRelaxed",Message=message}));
            string? pvfSha256=null;
            if(gameplay.LocalAccountEnabled)
            {
                options.ConfigureLocalGameChannels(includeRaids:options.NativeGameCodec,includeTowns:options.NativeGameCodec,includeCatalog:options.NativeGameCodec);
                string? clientDirectory=string.IsNullOrWhiteSpace(gameplay.ClientDirectory)?null:Path.GetFullPath(gameplay.ClientDirectory,root);
                // 联机开服不看本机客户端。
                var pvfIdentity=await PvfStartupIntegrity.CheckAsync(effective.PvfPath,options.RemoteAccess?null:clientDirectory,builder.Configuration["Resources:PvfSha256"]);
                pvfSha256=pvfIdentity.Server.Sha256;
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Kind="PvfStartupIdentity",Identity=pvfIdentity}));
            }
            string database=GameDatabase(effective.OwnedRuntimePath("Storage:Database"),gameplay.LocalAccountEnabled),
                diagnostics=effective.OwnedRuntimePath("Diagnostics:Frames"),stop=effective.OwnedRuntimePath("Lifecycle:StopFile");
            using var access=LockPlayers(database);
            LocalTitleBookPackets.DatabasePath=database;
            NativeClientViewFlags.Path=Path.Combine(Path.GetDirectoryName(database)!,"client-view-flags.json");
            NativeClientViewFlags.ShowStoryDigestFile=Path.Combine(root,"runtime","show-story-digest.flag");
            string? testDatabase=testModules.CounterEnabled ? effective.OwnedRuntimePath("Storage:TestDatabase") : null;
            if(testDatabase!=null && (!testDatabase.StartsWith(Path.Combine(root,"runtime","test-modules")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                || string.Equals(testDatabase,database,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Test counter database must be separate and under Next/runtime/test-modules");
            if(!requestStop && !prepareClient && !checkInputs)
            {
                runtimeLog=new RuntimeLogging(root,runId:runId);
                fatalHandler=(_,eventArgs)=>WriteFatal(runtimeLog,eventArgs.ExceptionObject as Exception ?? new Exception(eventArgs.ExceptionObject?.ToString()),"AppDomain.UnhandledException");
                unobservedHandler=(_,eventArgs)=>WriteFatal(runtimeLog,eventArgs.Exception,"TaskScheduler.UnobservedTaskException");
                AppDomain.CurrentDomain.UnhandledException+=fatalHandler;
                TaskScheduler.UnobservedTaskException+=unobservedHandler;
            }
            builder.Logging.AddProvider(runtimeLog!);
            string pvf=effective.PvfPath,probe=effective.PvfProbe;
            if(File.Exists(stop)) File.Delete(stop); // Owned stop request only; never touches the original service.
            builder.Services.Configure<HostOptions>(o=>o.ShutdownTimeout=TimeSpan.FromSeconds(15));
            builder.Services.AddSingleton(sp=>
            {
                var carry=gameplay.LocalAccountEnabled?sp.GetRequiredService<LocalPlayerMailPolicy>():null;
                return Path.GetFileName(database).Equals("players.sqlite3",StringComparison.OrdinalIgnoreCase)
                    ?SqliteStateStore.OpenPlayers(database,root,carry,reuseConnections:true):new SqliteStateStore(database,carry);
            });
            builder.Services.AddSingleton<IStateStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
            if(gameplay.LocalAccountEnabled)
            {
                builder.Services.AddSingleton(new LocalGmPolicy(gameplay.GmAccounts));
                builder.Services.AddSingleton(sp=>
                {
                    var logger=sp.GetRequiredService<ILogger<GameplayEventLogs>>();
                    return new GameplayEventLogs(database,(kind,error)=>logger.LogWarning(error,"Gameplay log write failed {Kind}",kind));
                });
                // 自循环商店单独一个库文件，跟玩家存档放在同一目录，但互不掺杂。
                builder.Services.AddSingleton(new SelfLoopStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(database))!,"self-loop.db"),database));
                builder.Services.AddSingleton(sp=>new LocalGmOperatorService(root,sp.GetRequiredService<LocalGmPolicy>(),
                    sp.GetRequiredService<ILogger<LocalGmOperatorService>>(),sp.GetRequiredService<LocalPvfItemTemplates>(),
                    webExecutor:gmWeb?()=>GmExecutor(sp,new FoundationExecutor(),gameplay.ClientDelegatedCombatEnabled):null,
                    route:session=>sp.GetRequiredService<TcpServer>().GameRoute(session),
                    craft:sp.GetRequiredService<LocalEquipmentCraftCatalog>()){TownWorld=sp.GetService<LocalPartyWorld>(),
                        Operations=new GmOperationsStore(database),DungeonName=id=>((LocalDungeonCatalog)sp.GetRequiredService<ILocalDungeonCatalog>()).DungeonName(id),
                        GuildClear=(actor,reward,token)=>sp.GetRequiredService<LocalGuildService>().ClearAsync(actor,reward,token),
                        Guilds=sp.GetRequiredService<LocalGuildService>});
                builder.Services.AddSingleton<ILocalEntryStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
                builder.Services.AddSingleton<ILocalAssetsStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
                builder.Services.AddSingleton<ILocalPlayerMailStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
                builder.Services.AddSingleton<ILocalSocialStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
            }
            if(testDatabase!=null)
            {
                var testStore=new SqliteStateStore(testDatabase);builder.Services.AddSingleton<ICounterStore>(testStore);
                if(testModules.SharedBoundaryEnabled)builder.Services.AddSingleton<IAdjustmentStore>(testStore);
            }
            if(partyEnabled)
            {
                var warning=LocalCompanionTeam.Configure(Path.Combine(Path.GetDirectoryName(pvf)!,"CompanionMaps.json"),pvfSha256);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Kind="CompanionResources",TownEnabled=true,LocalCompanionTeam.Available,
                    LogLevel=warning==null?"Information":"Warning",Message=warning??"智能队友地图已加载。"}));
            }
            builder.Services.AddSingleton(_=>new PvfResourceProvider(pvf,effective.ClientProfilePath,
                Path.Combine(root,"runtime","cache"),pvfSha256,stableSource:true));
            builder.Services.AddSingleton(sp=>new AdventureResources(sp.GetRequiredService<PvfResourceProvider>(),
                sp.GetRequiredService<ILogger<AdventureResources>>()));
            builder.Services.AddSingleton<LocalAvatarCompoundCatalog>();
            builder.Services.AddSingleton<LocalAbsoluteAvatarCatalog>();
            builder.Services.AddSingleton<LocalUniqueAvatarCatalog>();
            builder.Services.AddSingleton<LocalAvatarDrillCatalog>();
            builder.Services.AddSingleton<LocalEmblemSocketCatalog>();
            builder.Services.AddSingleton<ILocalInventoryActionCatalog,LocalInventoryActionCatalog>();
            builder.Services.AddSingleton<ILocalCountTicketCatalog,LocalCountTicketCatalog>();
            builder.Services.AddSingleton<ILocalTagItemCatalog,LocalTagItemCatalog>();
            builder.Services.AddSingleton<ILocalRentalCatalog,LocalRentalCatalog>();
            builder.Services.AddSingleton<ILocalWeddingCatalog,LocalWeddingCatalog>();
            builder.Services.AddSingleton<LocalAvatarConversionCatalog>();
            builder.Services.AddSingleton<LocalAvatarDisassemblyCatalog>();
            builder.Services.AddSingleton<LocalEmblemCompoundCatalog>();
            builder.Services.AddSingleton<LocalAuraSkinCatalog>();
            builder.Services.AddSingleton<LocalPetNameCatalog>();
            builder.Services.AddSingleton<LocalPetChangeCatalog>();
            builder.Services.AddSingleton(sp=>new LocalPrivilegeRentalCatalog(sp.GetRequiredService<PvfResourceProvider>()));
            builder.Services.AddSingleton<ILocalPrivilegeRentalCatalog>(sp=>sp.GetRequiredService<LocalPrivilegeRentalCatalog>());
            builder.Services.AddSingleton<IResourceProvider>(sp=>sp.GetRequiredService<PvfResourceProvider>());
            builder.Services.AddSingleton(sp=>new LocalGmApcCatalog(sp.GetRequiredService<PvfResourceProvider>()));
            if(gameplay.LocalAccountEnabled)
            {
                builder.Services.AddSingleton<LocalTitleBookCatalog>();
                builder.Services.AddSingleton(sp=>new LocalCharacterTemplates(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalPvfCharacterRenameCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalSkillCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalSkillCatalog>(sp=>sp.GetRequiredService<LocalSkillCatalog>());
                builder.Services.AddSingleton(sp=>new LocalProgressionCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalProgressionCatalog>(sp=>sp.GetRequiredService<LocalProgressionCatalog>());
                builder.Services.AddSingleton(sp=>new LocalQuestCatalog(sp.GetRequiredService<PvfResourceProvider>(),gameplay.ExperienceMultiplier));
                builder.Services.AddSingleton<ILocalQuestCatalog>(sp=>sp.GetRequiredService<LocalQuestCatalog>());
                builder.Services.AddSingleton(sp=>new LocalArcadeCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalArcadeCatalog>(sp=>sp.GetRequiredService<LocalArcadeCatalog>());
                builder.Services.AddSingleton(sp=>new LocalCommerceCatalog(sp.GetRequiredService<PvfResourceProvider>())
                {
                    BattlePassSchedule=gameplay.BattlePassSchedule()
                });
                builder.Services.AddSingleton(sp=>new LocalDisguiseCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalUniqueAvatarActionCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalAvatarCloneCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalCommerceCatalog>(sp=>sp.GetRequiredService<LocalCommerceCatalog>());
                builder.Services.AddSingleton(sp=>new LocalPvfContainerCouponCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalPvfCargoStageGiftCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalEquipmentCraftCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                    sp.GetRequiredService<LocalCommerceCatalog>(),sp.GetRequiredService<LocalPvfItemTemplates>(),sp.GetService<LocalOculusBossEquipmentCatalog>()));
                builder.Services.AddSingleton<ILocalEquipmentCraftCatalog>(sp=>sp.GetRequiredService<LocalEquipmentCraftCatalog>());
                builder.Services.AddSingleton(sp=>new LocalPvfAncientHeroLuckyBoxCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalPvfRandomBoxCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalSewingCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalDanjinCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<LocalVendingCatalog>();
                builder.Services.AddSingleton(sp=>new Lazy<LocalFavorRules>(()=>LocalFavorCatalog.Load(sp.GetRequiredService<PvfResourceProvider>())));
                builder.Services.AddSingleton<LocalMonsterCardCatalog>();
                builder.Services.AddSingleton(sp=>new LocalCashAvatarCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalCashAvatarCatalog>(sp=>sp.GetRequiredService<LocalCashAvatarCatalog>());
                builder.Services.AddSingleton(sp=>new LocalPvfItemTemplates(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalItemTemplates>(sp=>sp.GetRequiredService<LocalPvfItemTemplates>());
                builder.Services.AddSingleton<LocalInventorySortCatalog>();
                builder.Services.AddSingleton(sp=>new LocalPlayerMailPolicy(sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<ILocalItemTemplates>()));
                builder.Services.AddSingleton<LocalWeaponSkinCatalog>();
                builder.Services.AddSingleton<ILocalPlayerMailPolicy>(sp=>sp.GetRequiredService<LocalPlayerMailPolicy>());
                // 积分商店目录：启动时按 GM 发道具同样的方式预加载每件商品模板（PVF 里不存在的不上架）。
                builder.Services.AddSingleton(sp=>{var items=sp.GetRequiredService<LocalPvfItemTemplates>();var commerce=sp.GetRequiredService<LocalCommerceCatalog>();
                    var avatars=sp.GetRequiredService<LocalCashAvatarCatalog>();var carrying=sp.GetRequiredService<LocalPlayerMailPolicy>();
                    return new LocalMileageCatalog(sp.GetRequiredService<PvfResourceProvider>(),id=>{var roots=commerce.PrepareGrantedItem(id,items);avatars.PrepareGiftBoxes(roots);
                        items.Prepare([id]);items.PrepareGm(id);if(items.GetGm(id) is null)commerce.PrepareGmSpecialItem(id);
                        if(items.GetGm(id) is null&&commerce.FindGmSpecialItem(id) is null)throw new InvalidDataException("Mileage product is absent");
                        carrying.Prepare(roots);});});
                builder.Services.AddSingleton<LocalTutorialCatalog>();
                builder.Services.AddSingleton<ILocalTutorialCatalog>(sp=>sp.GetRequiredService<LocalTutorialCatalog>());
                builder.Services.AddSingleton<ILocalCharacterTemplates>(sp=>new LocalGameplayCharacterTemplates(sp.GetRequiredService<LocalCharacterTemplates>(),sp.GetRequiredService<ILocalSkillCatalog>(),sp.GetRequiredService<ILocalProgressionCatalog>(),tutorials:sp.GetRequiredService<ILocalTutorialCatalog>(),items:sp.GetRequiredService<LocalPvfItemTemplates>()));
                builder.Services.AddSingleton(sp=>new LocalTownRoutes(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new Lazy<LocalWeiyangRules?>(()=>LocalWeiyangCatalog.Load(sp.GetRequiredService<PvfResourceProvider>())));
                builder.Services.AddSingleton(sp=>new Lazy<LocalEvildomWarRules?>(()=>LocalEvildomWarCatalog.Load(sp.GetRequiredService<PvfResourceProvider>(),
                    sp.GetRequiredService<LocalPvfItemTemplates>())));
                builder.Services.AddSingleton(sp=>new Lazy<LocalExileRules?>(()=>LocalExileCatalog.Load(sp.GetRequiredService<PvfResourceProvider>(),
                    sp.GetRequiredService<LocalPvfItemTemplates>())));
                builder.Services.AddSingleton(sp=>new Lazy<LocalBlackCrowRules?>(()=>LocalBlackCrowCatalog.Load(
                    sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<LocalPvfItemTemplates>())));
                builder.Services.AddSingleton<ILocalTeleportCatalog>(sp=>sp.GetRequiredService<LocalPvfItemTemplates>().Teleports);
                builder.Services.AddSingleton(sp=>new LocalFateCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalFateCatalog>(sp=>sp.GetRequiredService<LocalFateCatalog>());
                builder.Services.AddSingleton(sp=>new LocalFateExchangeCatalog(sp.GetRequiredService<PvfResourceProvider>(),null));
                builder.Services.AddSingleton<ILocalFateExchangeCatalog>(sp=>sp.GetRequiredService<LocalFateExchangeCatalog>());
                builder.Services.AddSingleton(sp=>new LocalFateRewardBoxCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalFateRewardBoxCatalog>(sp=>sp.GetRequiredService<LocalFateRewardBoxCatalog>());
                builder.Services.AddSingleton<ILocalTownRoutes>(sp=>new LocalFateTownRoutes(sp.GetRequiredService<LocalTownRoutes>(),sp.GetRequiredService<ILocalFateCatalog>()));
                builder.Services.AddSingleton<ILocalDungeonCatalog>(sp=>new LocalDungeonCatalog(sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<ILocalQuestCatalog>(),
                    gameplay.ClientDelegatedCombatEnabled?sp.GetRequiredService<ILocalWisdomEquipmentCatalog>():null,tutorials:sp.GetRequiredService<ILocalTutorialCatalog>(),towns:sp.GetRequiredService<LocalTownRoutes>())
                    {
                        GuildDungeonUnlocked=(actor,id)=>sp.GetService<LocalGuildService>()?.DungeonOpen(actor,id)==true,
                        GuildOf=actor=>sp.GetService<LocalGuildService>()?.GuildOf(actor)??0,
                        Event2514Enabled=Environment.GetEnvironmentVariable("SERVE100_EVENT_2514")=="1"
                    });
                builder.Services.AddSingleton(sp=>new LocalOculusCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalOculusCatalog>(sp=>sp.GetRequiredService<LocalOculusCatalog>());
                builder.Services.AddSingleton(sp=>new LocalOculusRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<LocalPvfItemTemplates>()));
                builder.Services.AddSingleton<ILocalOculusRewardCatalog>(sp=>sp.GetRequiredService<LocalOculusRewardCatalog>());
                if(gameplay.ClientDelegatedCombatEnabled)
                {
                    builder.Services.AddSingleton(sp=>new LocalDungeonExperienceCatalog(sp.GetRequiredService<PvfResourceProvider>(),gameplay.ExperienceMultiplier));
                    builder.Services.AddSingleton<ILocalDungeonExperienceCatalog>(sp=>sp.GetRequiredService<LocalDungeonExperienceCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalDungeonDropCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>(),sp.GetRequiredService<ILocalWisdomEquipmentCatalog>()));
                    builder.Services.AddSingleton<ILocalDungeonDropCatalog>(sp=>sp.GetRequiredService<LocalDungeonDropCatalog>());
                    builder.Services.AddSingleton<ILocalDungeonObjectDropCatalog>(sp=>sp.GetRequiredService<LocalDungeonDropCatalog>());
                    builder.Services.AddSingleton<ILocalDungeonCompletionRewardCatalog>(sp=>sp.GetRequiredService<LocalDungeonDropCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalAwakeningMaterialDropCatalog(
                        sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<LocalPvfItemTemplates>()));
                    builder.Services.AddSingleton<ILocalAwakeningMaterialDropCatalog>(sp=>sp.GetRequiredService<LocalAwakeningMaterialDropCatalog>());
                    // Oculus' final Boss is an explicit semiraid reward owner.
                    // Keep its equipment source separate from the ordinary
                    // dungeon pool so all three PVF modes use the same frozen
                    // Wisdom equipment candidates and fallback rates.
                    builder.Services.AddSingleton(sp=>new LocalOculusBossEquipmentCatalog(
                        sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<LocalPvfItemTemplates>()));
                    builder.Services.AddSingleton<ILocalOculusBossEquipmentCatalog>(sp=>sp.GetRequiredService<LocalOculusBossEquipmentCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalWisdomEquipmentCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>(),sp.GetRequiredService<LocalOculusBossEquipmentCatalog>(),
                        gameplay.WisdomEpicPerMillion,gameplay.WisdomMythicPerMillion));
                    builder.Services.AddSingleton<ILocalWisdomEquipmentCatalog>(sp=>sp.GetRequiredService<LocalWisdomEquipmentCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalDungeonCardRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>()));
                    builder.Services.AddSingleton<LocalAltarPrizeCatalog>();
                    builder.Services.AddSingleton<ILocalDungeonCardRewardCatalog>(sp=>sp.GetRequiredService<LocalDungeonCardRewardCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalDungeonPaidCardRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>()));
                    builder.Services.AddSingleton(sp=>new LocalGhentPremiumCardRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>(),sp.GetRequiredService<LocalDungeonPaidCardRewardCatalog>(),challengeOnly:true));
                    builder.Services.AddSingleton<ILocalDungeonPaidCardRewardCatalog>(sp=>sp.GetRequiredService<LocalGhentPremiumCardRewardCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalGhentSpecialRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<LocalPvfItemTemplates>()));
                    builder.Services.AddSingleton<ILocalDungeonSpecialRewardCatalog>(sp=>sp.GetRequiredService<LocalGhentSpecialRewardCatalog>());
                }
                var channels=LocalChannelCatalog.Read(Path.GetFullPath(gameplay.ChannelScript,root),includeOculus:true,includeRaids:options.NativeGameCodec,includeTowns:options.NativeGameCodec,publishAll:options.NativeGameCodec);
                builder.Services.AddSingleton(channels);
                builder.Services.AddSingleton(sp=>new LocalChannelSettings(
                    Path.Combine(Path.GetDirectoryName(Path.GetFullPath(database))!,"channel-settings.json"),
                    channels.Rows.Select(row=>row.Id)));
                if(options.HttpPort!=0)
                {
                    // 外网多账号：令牌经原生 1/1 登录请求带上来，只有原生 codec 路由 1/1。
                    if(!options.NativeGameCodec)throw new InvalidOperationException("Server:HttpPort (multi-account login) requires Server:NativeGameCodec=true");
                    var remoteAccounts=new RemoteAccounts(Path.Combine(root,"runtime","data","accounts.db"),TimeSpan.FromHours(options.TicketLifetimeHours));
                    builder.Services.AddSingleton(remoteAccounts);
                    // 只给单机服用；控制台看到这一行才会提前打开游戏。
                    if(!options.RemoteAccess&&remoteAccounts.AcceptPreissued(Environment.GetEnvironmentVariable("SERVE100_PREISSUED_LOGIN")))
                        Console.WriteLine("PreissuedLoginAccepted");
                    builder.Services.AddSingleton<IHostedService>(sp=>new RemoteLoginHttpService(options,remoteAccounts,sp.GetRequiredService<ILoggerFactory>().CreateLogger<RemoteLoginHttpService>())
                        {CdkOperators=sp.GetService<LocalGmOperatorService>()});
                }
                if(options.NativeGameCodec)
                    builder.Services.AddSingleton(sp=>new LocalDuelLobby(root,sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<LocalCharacterTemplates>()));
                builder.Services.AddSingleton(sp=>new LocalEntryModule(sp.GetRequiredService<ILocalEntryStore>(),channels.ChannelScript,
                    ()=>sp.GetRequiredService<TcpServer>().GamePort,channels,id=>sp.GetRequiredService<TcpServer>().GameChannelPort(id),sp.GetService<RemoteAccounts>(),
                    sp.GetService<LocalPartyWorld>(),options,partyOptions,sp.GetService<LocalDuelLobby>(),sp.GetService<LocalGuildService>(),sp.GetService<ILocalQuestCatalog>(),sp.GetRequiredService<LocalChannelSettings>()));
                if(gameplay.ClientDelegatedCombatEnabled)
                    builder.Services.AddSingleton(sp=>new LocalSemiRaidReconnect(sp.GetRequiredService<ILocalAssetsStore>(),
                        crow:()=>sp.GetRequiredService<Lazy<LocalBlackCrowRules?>>().Value,logger:sp.GetRequiredService<ILogger<LocalSemiRaidReconnect>>()));
                builder.Services.AddSingleton(sp=>new LocalDeathLifecycle(sp.GetService<LocalSemiRaidReconnect>()?.Wrap(sp.GetRequiredService<LocalEntryModule>())
                    ??sp.GetRequiredService<LocalEntryModule>(),sp.GetRequiredService<ILocalOculusCatalog>(),reconnect:sp.GetService<LocalSemiRaidReconnect>(),
                    dropSource:gameplay.ClientDelegatedCombatEnabled?sp.GetRequiredService<ILocalDungeonDropCatalog>():null,
                    blackCrow:gameplay.ClientDelegatedCombatEnabled?()=>sp.GetRequiredService<Lazy<LocalBlackCrowRules?>>().Value:null,
                    aeterna:gameplay.ClientDelegatedCombatEnabled?()=>((LocalDungeonCatalog)sp.GetRequiredService<ILocalDungeonCatalog>()).Expedition.Rules:null,
                    world:sp.GetService<LocalPartyWorld>()));
            }
            if(partyEnabled)
                builder.Services.AddSingleton(sp=>{
                var world=new LocalPartyWorld(partyOptions,options,sp.GetRequiredService<ILoggerFactory>().CreateLogger<LocalPartyWorld>(),
                    sp.GetRequiredService<LocalChannelCatalog>())
                {
                    // 玩家交易：跨账号单事务互换，复用玩家邮件已预热的 PVF 交易限制/重量策略。
                    TradeStore=gameplay.LocalAccountEnabled?sp.GetRequiredService<SqliteStateStore>():null,
                    DuelRecords=gameplay.LocalAccountEnabled?sp.GetRequiredService<SqliteStateStore>():null,
                    TradePolicy=gameplay.LocalAccountEnabled?sp.GetService<ILocalPlayerMailPolicy>():null,
                    ExpertServices=gameplay.LocalAccountEnabled&&gameplay.ClientDelegatedCombatEnabled?ExpertServices(sp):null
                };
                if(gameplay.ClientDelegatedCombatEnabled)
                    world.CompanionCatalog(sp.GetRequiredService<ILocalSkillCatalog>(),sp.GetRequiredService<ILocalProgressionCatalog>(),
                        sp.GetService<ILocalTownRoutes>());
                return world;
                });
            if(gameplay.LocalAccountEnabled)
                builder.Services.AddSingleton(sp=>new LocalGuildService(new Serve100.Infrastructure.Storage.LocalGuildFileStore(root),
                    sp.GetService<LocalPartyWorld>(),sp.GetRequiredService<ILoggerFactory>().CreateLogger<LocalGuildService>())
                    {CargoStore=sp.GetRequiredService<SqliteStateStore>(),DonationStore=sp.GetRequiredService<SqliteStateStore>(),
                        CargoTransfersEnabled=gameplay.GuildCargoTransfersEnabled,DatabasePath=database});
            builder.Services.AddSingleton(_=>new JsonLinesDiagnosticSink(diagnostics,ownedRoot:root));
            builder.Services.AddSingleton<IDiagnosticSink>(sp=>sp.GetRequiredService<JsonLinesDiagnosticSink>());
            builder.Services.AddSingleton(sp=>new TcpServer(options,RouteRegistry.Foundation(gameplay.LocalAccountEnabled
                    ? GameplayRoutes(sp,gameplay.ClientDelegatedCombatEnabled)
                    : CounterModule.Routes(testModules.CounterEnabled).Concat(AdjustmentModule.Routes(testModules.SharedBoundaryEnabled)),preserveEntryEvidence:!gameplay.LocalAccountEnabled),
                sp.GetRequiredService<IDiagnosticSink>(),sp.GetRequiredService<ILogger<TcpServer>>(),gameplay.LocalAccountEnabled
                    ? ()=>sp.GetRequiredService<LocalGmOperatorService>().Register(new GameSession(options.SessionQueueCapacity,GameplayExecutor(sp,gameplay.ClientDelegatedCombatEnabled))
                        {RecordEvent=sp.GetRequiredService<GameplayEventLogs>().Record})
                    : testModules.CounterEnabled
                    ? ()=>new GameSession(options.SessionQueueCapacity,testModules.SharedBoundaryEnabled
                        ? new AdjustmentExecutor(sp.GetRequiredService<ICounterStore>(),sp.GetRequiredService<IAdjustmentStore>())
                        : new CounterExecutor(sp.GetRequiredService<ICounterStore>())) : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalDeathLifecycle>() : null,runId:runtimeLog!.RunId,
                nativePartyNotices:gameplay.LocalAccountEnabled&&gameplay.NativePartyNotices,nativeChannelInformation:gameplay.LocalAccountEnabled,
                petNames:gameplay.LocalAccountEnabled?sp.GetRequiredService<LocalPetNameCatalog>():null,
                proficiency:gameplay.LocalAccountEnabled?sp.GetRequiredService<LocalProgressionCatalog>():null,
                skills:gameplay.LocalAccountEnabled?sp.GetRequiredService<ILocalSkillCatalog>():null,
                nativeTownProfile140:gameplay.NativeTownProfile140,relayDirectory:sp.GetService<LocalPartyWorld>()?.RelayDirectory,
                gameChannelAllowed:sp.GetService<LocalChannelSettings>() is {} channelLimits?channelLimits.IsEnabled:null)
                {Guilds=sp.GetService<LocalGuildService>()});
            builder.Services.AddSingleton<IHostedService>(sp=>new FoundationService(sp.GetRequiredService<TcpServer>(),sp.GetRequiredService<IStateStore>(),
                sp.GetRequiredService<IResourceProvider>(),sp.GetRequiredService<IHostApplicationLifetime>(),sp.GetRequiredService<ILogger<FoundationService>>(),probe,stop,
                testModules.CounterEnabled ? sp.GetRequiredService<ICounterStore>() : null,
                testModules.SharedBoundaryEnabled ? sp.GetRequiredService<IAdjustmentStore>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<ILocalEntryStore>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalCharacterTemplates>() : null,root,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalTownRoutes>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<ILocalDungeonCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalSkillCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalProgressionCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalQuestCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalCommerceCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalPvfItemTemplates>() : null,runtimeLog,
                gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalDungeonExperienceCatalog>() : null,
                gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalDungeonDropCatalog>() : null,
                gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalAwakeningMaterialDropCatalog>() : null,
                gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalOculusBossEquipmentCatalog>() : null,
                gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalDungeonCardRewardCatalog>() : null,
                gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalDungeonPaidCardRewardCatalog>() : null,
                gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalGhentPremiumCardRewardCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalPlayerMailPolicy>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalCashAvatarCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalFateCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalFateExchangeCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalFateRewardBoxCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalArcadeCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalEquipmentCraftCatalog>() : null,
                gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalGhentSpecialRewardCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalOculusCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalOculusRewardCatalog>() : null,
                gameplay.LocalAccountEnabled && sp.GetRequiredService<LocalGmPolicy>().CanUse(LocalAccountSnapshot.LocalAccount),
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalPvfRandomBoxCatalog>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalPvfAncientHeroLuckyBoxCatalog>() : null,
                 altarPrizes:gameplay.ClientDelegatedCombatEnabled ? sp.GetRequiredService<LocalAltarPrizeCatalog>() : null,
                 disguises:gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalDisguiseCatalog>() : null,
                 characterRenames:gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalPvfCharacterRenameCatalog>() : null,
                 cargoStageGifts:gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalPvfCargoStageGiftCatalog>() : null,
                 wisdomEquipment:gameplay.ClientDelegatedCombatEnabled?sp.GetRequiredService<LocalWisdomEquipmentCatalog>():null,
                 tutorials:gameplay.LocalAccountEnabled?sp.GetRequiredService<LocalTutorialCatalog>():null,
                 vending:gameplay.LocalAccountEnabled?sp.GetRequiredService<LocalVendingCatalog>():null,
                 scrollGuilds:gameplay.LocalAccountEnabled?sp.GetRequiredService<LocalGuildService>():null,
                 titleBook:sp.GetService<LocalTitleBookCatalog>()));
            if(gameplay.LocalAccountEnabled)builder.Services.AddSingleton<IHostedService>(sp=>sp.GetRequiredService<LocalGmOperatorService>());
            if(gameplay.LocalAccountEnabled)
                builder.Services.AddSingleton<LocalShortcutService>(sp=>
                {
                    var operators=sp.GetRequiredService<LocalGmOperatorService>();var equipment=sp.GetRequiredService<LocalEquipmentCraftCatalog>();
                    return new LocalShortcutService(()=>operators.Sessions,session=>sp.GetRequiredService<TcpServer>().GameRoute(session),
                        opcode=>sp.GetRequiredService<TcpServer>().GameHandler(opcode),sp.GetRequiredService<ILocalCommerceCatalog>(),
                        template=>equipment.FindEquipment(template)?.Rarity??sp.GetRequiredService<LocalCommerceCatalog>().Rarity(template),sp.GetRequiredService<ILogger<LocalShortcutService>>(),
                        ()=>operators.Operations?.AssistEnabled()??true,quests:sp.GetRequiredService<ILocalQuestCatalog>());
                });
            if(gameplay.LocalAccountEnabled)builder.Services.AddSingleton<IHostedService>(sp=>sp.GetRequiredService<LocalShortcutService>());
            if(gmWeb && gameplay.LocalAccountEnabled)
                builder.Services.AddSingleton(sp=>new AuctionBotService(database,sp.GetRequiredService<LocalPvfItemTemplates>(),
                    sp.GetRequiredService<SqliteStateStore>(),sp.GetRequiredService<ILocalCommerceCatalog>(),sp.GetRequiredService<ILogger<AuctionBotService>>()));
            if(gmWeb && gameplay.LocalAccountEnabled)
                builder.Services.AddSingleton<IHostedService>(sp=>sp.GetRequiredService<AuctionBotService>());
            if(gmWeb && gameplay.LocalAccountEnabled)
                builder.Services.AddSingleton(sp=>new GmWebService(root,pvf,effective.ClientProfilePath,database,
                    sp.GetRequiredService<LocalGmOperatorService>(),sp.GetRequiredService<LocalPvfItemTemplates>(),
                    sp.GetRequiredService<ILocalQuestCatalog>(),sp.GetRequiredService<ILocalCommerceCatalog>(),
                    sp.GetRequiredService<ILogger<GmWebService>>(),sp.GetRequiredService<SqliteStateStore>(),
                    sp.GetRequiredService<LocalSkillCatalog>(),sp.GetRequiredService<ILocalProgressionCatalog>(),
                    string.IsNullOrWhiteSpace(gameplay.ClientDirectory)?null:Path.GetFullPath(gameplay.ClientDirectory,root),
                    sp.GetService<ILocalFateCatalog>(),sp.GetService<ILocalEquipmentCraftCatalog>()){LoginAccounts=sp.GetService<RemoteAccounts>(),Guilds=sp.GetService<LocalGuildService>(),AdventureRules=sp.GetRequiredService<AdventureResources>().Rules,
                        ChannelCatalog=sp.GetRequiredService<LocalChannelCatalog>(),ChannelSettings=sp.GetRequiredService<LocalChannelSettings>(),
                        ChannelPort=id=>sp.GetRequiredService<TcpServer>().GameChannelPort(id),
                        SinglePlayerProfiles=!options.RemoteAccess&&options.Address=="127.0.0.1",
                        Dungeons=(LocalDungeonCatalog)sp.GetRequiredService<ILocalDungeonCatalog>(),Drops=sp.GetService<LocalDungeonDropCatalog>(),
                        WisdomEquipment=sp.GetService<LocalWisdomEquipmentCatalog>(),
                        SpecialLimit=dungeon=>sp.GetService<ILocalDungeonSpecialRewardCatalog>()?.DailyLimit(dungeon)??0,
                        WardrobeResources=sp.GetRequiredService<PvfResourceProvider>(),
                        WeiyangRules=sp.GetRequiredService<Lazy<LocalWeiyangRules?>>(),
                        WeaponSkinCatalog=sp.GetRequiredService<LocalWeaponSkinCatalog>(),
                        WorldDrops=sp.GetService<LocalAwakeningMaterialDropCatalog>(),SelfLoop=sp.GetService<SelfLoopStore>(),
                        LuckyBoxes=sp.GetService<LocalPvfAncientHeroLuckyBoxCatalog>()});
            if(gmWeb && gameplay.LocalAccountEnabled)
                builder.Services.AddSingleton<IHostedService>(sp=>sp.GetRequiredService<GmWebService>());
            var host=builder.Build();Exception? primaryFailure=null;
            try
            {
                // 以当前配置实际构造 TCP 路由和会话执行器，不启动监听器或游戏。
                if(Environment.GetEnvironmentVariable("SERVE100_ROUTE_DUMP_ONLY")=="1")
                {
                    if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SERVE100_ROUTE_DUMP")))
                        throw new ArgumentException("SERVE100_ROUTE_DUMP is required for a route-only run");
                    _=host.Services.GetRequiredService<TcpServer>();
                    if(gameplay.LocalAccountEnabled&&gameplay.ClientDelegatedCombatEnabled)
                    {
                        host.Services.GetRequiredService<LocalTutorialCatalog>().Prepare();
                        host.Services.GetRequiredService<LocalTownRoutes>().Prepare();
                        host.Services.GetRequiredService<LocalQuestCatalog>().Prepare();
                        host.Services.GetRequiredService<LocalWisdomEquipmentCatalog>().Prepare();
                        var dungeons=(LocalDungeonCatalog)host.Services.GetRequiredService<ILocalDungeonCatalog>();
                        host.Services.GetRequiredService<LocalDungeonDropCatalog>().Prepare(dungeons.PreparedDefinitions());
                    }
                    if(gameplay.LocalAccountEnabled)_=GameplayExecutor(host.Services,gameplay.ClientDelegatedCombatEnabled);
                    return 0;
                }
                var log=host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Serve100.Runtime");
                log.LogInformation("ServerRunStarting {RunId} {EventsPath} {HostPath}",runtimeLog!.RunId,runtimeLog.EventsPath,typeof(Program).Assembly.Location);
                if(options.RemoteAccess)log.LogWarning("RemoteAccessEnabled Address={Address} AllowedRemoteAddresses={Allowed}",options.Address,
                    options.AllowedRemoteAddresses.Length==0?"(不限制)":string.Join(",",options.AllowedRemoteAddresses));
                log.LogInformation("StartupBootstrap Milliseconds={Milliseconds}",Math.Round(bootstrapClock.Elapsed.TotalMilliseconds,2));
                var servicesClock=System.Diagnostics.Stopwatch.StartNew();
                _=host.Services.GetServices<IHostedService>().ToArray();
                log.LogInformation("StartupPhase Phase={Phase} Milliseconds={Milliseconds}","ServiceConstruction",Math.Round(servicesClock.Elapsed.TotalMilliseconds,2));
                var loading=host.Services.GetRequiredService<PvfResourceProvider>().StartupMilliseconds;
                log.LogInformation("StartupResourceOpen ArchiveMilliseconds={ArchiveMilliseconds} ParsedCacheMilliseconds={ParsedCacheMilliseconds} TextCacheMilliseconds={TextCacheMilliseconds} PreparedEntries={PreparedEntries} Parallel=true",
                    Math.Round(loading.Archive,2),Math.Round(loading.ParsedCache,2),Math.Round(loading.TextCache,2),host.Services.GetRequiredService<PvfResourceProvider>().PreparationCacheInfo.Entries);
                if(File.Exists(database))LocalPlayPolicy.Current=LocalPlayPolicyStore.Load(database);
                LocalHotUpdateStore.MigrateLegacy(database);
                LocalHotUpdateOverrides.Loader=()=>LocalHotUpdateStore.Load(database);
                LocalHotUpdateOverrides.Invalidate();
                await host.StartAsync();
                if(gameplay.LocalAccountEnabled)
                    log.LogInformation("LocalExperienceEventConfigured Multiplier={Multiplier} QuestCompletion=true MonsterDeath={MonsterDeath} Policy=LocalExperienceEvent/v1",gameplay.ExperienceMultiplier,gameplay.ClientDelegatedCombatEnabled);
                await ObserveDiagnosticsAsync(host,runtimeLog);
                log.LogInformation("ServerRunStopped {RunId}",runtimeLog.RunId);
            }
            catch(Exception error){primaryFailure=error;throw;}
            finally{await DisposeHostAsync(host,runtimeLog!,primaryFailure);}
            await runtimeLog!.DisposeAsync();return 0;
        }
        catch(Exception ex) { if(runtimeLog!=null)WriteFatal(runtimeLog,ex,"Main.StartupOrShutdownFailed");Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Outcome="StartupOrShutdownFailed",RunId=runtimeLog?.RunId,Error=ex.ToString()}));return 1; }
        finally
        {
            if(fatalHandler!=null)AppDomain.CurrentDomain.UnhandledException-=fatalHandler;
            if(unobservedHandler!=null)TaskScheduler.UnobservedTaskException-=unobservedHandler;
            if(runtimeLog!=null){try{await runtimeLog.DisposeAsync();}catch(Exception error){Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="RuntimeLogDrainFailed",RunId=runtimeLog.RunId,Error=error.ToString()}));}}
            Console.SetOut(originalOut);Console.SetError(originalError);
            Exception? consoleFailure=null;
            foreach(var writer in new[]{boundedOut,boundedError})
                try{writer?.Dispose();}catch(Exception error){consoleFailure??=error;originalError.WriteLine("Bounded console drain failed: "+error);}
            if(consoleFailure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(consoleFailure).Throw();
        }
    }
    private static void WriteFatal(RuntimeLogging logger,Exception error,string origin)
    {try{logger.Fatal(error,origin);}catch(Exception failure){Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="FatalLogWriteFailed",RunId=logger.RunId,Origin=origin,OriginalError=error.ToString(),LoggingError=failure.ToString()}));}}
    internal static async Task DisposeHostAsync(IHost host,RuntimeLogging runtimeLog,Exception? primaryFailure)
    {
        try
        {
            if(host is IAsyncDisposable asyncHost)await asyncHost.DisposeAsync();
            else host.Dispose();
        }
        catch(Exception cleanup) when(primaryFailure!=null)
        {
            WriteFatal(runtimeLog,cleanup,"HostDisposeSecondaryFailure");
            Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="HostDisposeSecondaryFailure",RunId=runtimeLog.RunId,
                OriginalError=primaryFailure.ToString(),CleanupError=cleanup.ToString()}));
        }
    }
    internal static async Task ObserveDiagnosticsAsync(IHost host,RuntimeLogging runtimeLog)
    {
        Task shutdown=host.WaitForShutdownAsync();
        Task completed=await Task.WhenAny(shutdown,runtimeLog.Completion,host.Services.GetRequiredService<JsonLinesDiagnosticSink>().Completion);
        if(completed!=shutdown)
        {
            Exception failure;
            try{await completed;failure=new InvalidOperationException("A diagnostic writer stopped while the server was still running");}
            catch(Exception error){failure=error;}
            WriteFatal(runtimeLog,failure,"DiagnosticsWriterFailure");
            // Logging itself may be broken: stop network ownership directly, then preserve the first disk failure.
            try{await host.Services.GetRequiredService<TcpServer>().StopAsync();}
            catch(Exception cleanup){Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="DiagnosticFailureNetworkCleanup",RunId=runtimeLog.RunId,Error=cleanup.ToString()}));}
            try{host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();await shutdown;}
            catch(Exception cleanup){Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="DiagnosticFailureHostCleanup",RunId=runtimeLog.RunId,Error=cleanup.ToString()}));}
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        await shutdown;
    }
    private static LocalExpertServices ExpertServices(IServiceProvider services)
    {
        var templates=services.GetRequiredService<LocalPvfItemTemplates>();var commerce=services.GetRequiredService<LocalCommerceCatalog>();
        return new(new(templates.ExpertJobs,services.GetRequiredService<LocalEquipmentCraftCatalog>(),
            id=>{templates.PrepareGm(id);return templates.GetGm(id);},commerce.RequireDisassembly,pieces:commerce.DisassemblyPieces),
            services.GetRequiredService<SqliteStateStore>());
    }
    private static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> GameplayRoutes(IServiceProvider services,bool delegatedCombat)
    {
        services.GetRequiredService<SqliteStateStore>().BindGuildContribution(services.GetRequiredService<LocalGuildService>().DailyContribution);
        var quests=services.GetRequiredService<ILocalQuestCatalog>();
        var questModule=new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync,services.GetRequiredService<ILocalTownRoutes>(),
            services.GetRequiredService<LocalPvfItemTemplates>().GmItemName);
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes=LocalSkillsModule.Routes(questModule
            .Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes(services.GetRequiredService<LocalEntryModule>().Routes(),services.GetRequiredService<LocalInventorySortCatalog>().Prepare,services.GetService<LocalPartyWorld>()),services.GetRequiredService<LocalAvatarCloneCatalog>().Prepare)),quests)
            .Concat(LocalCommerceModule.Routes(services.GetRequiredService<LocalGmOperatorService>()))
            .Concat(LocalLotteryModule.Routes(services.GetRequiredService<LocalGmOperatorService>()))
            .Concat(LocalEquipmentCraftModule.Routes(services.GetRequiredService<LocalGmOperatorService>(),services.GetService<LocalPartyWorld>()))
            .Concat(LocalPotionModule.Routes()).Concat(LocalTeleportModule.Routes(quests)).Concat(LocalPlayerMailModule.Routes(world:services.GetService<LocalPartyWorld>())).Concat(LocalFateExchangeModule.Routes())
            .Concat(LocalFateExchangeModule.TradingRoutes())
            .Concat(LocalAmalgamationModule.Routes()).Concat(LocalBlackCrowRemodelModule.Routes())
            .Concat(LocalBlackCrowToolsModule.Routes())
            .Select(LocalClassChangeModule.WithReplacementState).Concat(new LocalClassChangeModule(quests).Routes())
            .Select(LocalGoldExpansionModule.WithState).Concat(LocalGoldExpansionModule.Routes());
        routes=LocalPlayerMailModule.WithInbox(routes);
        routes=new LocalQuestQuestionModule(quests).Routes(routes);
        routes=LocalCommunicatorModule.Routes(routes);
        routes=LocalSocialModule.Routes(routes,services.GetService<LocalPartyWorld>(),services.GetService<ILocalSocialStore>());
        routes=LocalAuctionModule.Routes(routes,services.GetRequiredService<SqliteStateStore>());
        routes=LocalBlacklistModule.Routes(routes,services.GetService<LocalPartyWorld>(),services.GetService<ILocalSocialStore>());
        routes=new LocalVideoCommunicationModule(quests).Routes(routes);
        routes=LocalArcadeModule.Routes(routes,services.GetService<LocalDuelLobby>(),delegatedCombat?services.GetService<LocalPartyWorld>():null);
        routes=LocalDuelComboModule.Routes(routes);
        routes=LocalOculusModule.Routes(routes,services.GetRequiredService<ILocalOculusCatalog>(),services.GetService<LocalPartyWorld>());
        routes=new LocalQuestTicketModule(quests).Routes(routes);
        routes=new LocalLevel100CapsuleModule(quests).Routes(routes);
        routes=LocalFatigueItemModule.Routes(routes);
        routes=LocalWatcherBoxModule.Routes(routes);
        routes=LocalMileageModule.Routes(routes);
        routes=LocalMiningCarbonModule.Routes(routes,services.GetRequiredService<LocalPvfItemTemplates>());
        routes=LocalAvatarDyeModule.Routes(routes);
        routes=routes.Concat(LocalContainerCouponModule.Routes());
        routes=LocalQualityBoxModule.Routes(routes);
        routes=LocalAutumnTitleUpgradeModule.Routes(routes);
        routes=LocalAvatarAbilityChangeModule.Routes(routes,ids=>services.GetRequiredService<LocalCommerceCatalog>().AvatarAbilityChanges.Prepare(ids));
        routes=LocalEquipmentDurabilityModule.Routes(routes);
        routes=routes.Concat(LocalAuraSkinModule.Routes(services.GetRequiredService<LocalAuraSkinCatalog>().Prepare,services.GetRequiredService<LocalAuraSkinCatalog>().PreparePet));
        routes=LocalAvatarConversionModule.Routes(routes,services.GetRequiredService<LocalAvatarConversionCatalog>().Prepare);
        routes=routes.Concat(LocalAvatarCompoundModule.Routes(services.GetRequiredService<LocalAvatarCompoundCatalog>().Prepare));
        routes=routes.Concat(LocalAbsoluteAvatarModule.Routes(services.GetRequiredService<LocalAbsoluteAvatarCatalog>().Prepare));
        routes=routes.Concat(LocalAvatarDisassemblyModule.Routes(services.GetRequiredService<LocalAvatarDisassemblyCatalog>().Prepare));
        routes=routes.Concat(LocalAvatarDrillModule.Routes(services.GetRequiredService<LocalAvatarDrillCatalog>().Prepare));
        routes=routes.Concat(LocalEmblemModule.Routes());
        routes=routes.Concat(LocalEmblemCompoundModule.Routes(services.GetRequiredService<LocalEmblemCompoundCatalog>().Prepare));
        routes=routes.Concat(LocalGuildCompoundModule.Routes());
        routes=routes.Select(x=>LocalUniqueAvatarModule.WithGauge(x,services.GetRequiredService<ILocalAssetsStore>())).Concat(LocalUniqueAvatarModule.Routes(services.GetRequiredService<LocalUniqueAvatarCatalog>().Prepare));
        routes=LocalPetHatchModule.Routes(routes);
        routes=LocalPetChangeModule.Routes(routes);
        routes=LocalCharacterRenameModule.Routes(routes);
        routes=LocalCharacterOrderModule.Routes(routes);
        routes=LocalPetRenameModule.Routes(routes);
        routes=LocalPetSpeechModule.Routes(routes);
        routes=LocalDisguiseModule.Routes(routes);
        routes=new LocalExperienceItemModule(services.GetRequiredService<LocalPvfItemTemplates>(),quests).Routes(routes);
        routes=LocalGuildBookModule.Routes(routes,services.GetRequiredService<LocalGuildService>());
        routes=routes.Concat(new LocalLevelTicketModule(quests).Routes());
        if(delegatedCombat)
        {
            Action<GmPickupNotice>? pickup=services.GetService<GmWebService>() is {} gmWeb?gmWeb.NotifyPickup:null;
            routes=LocalRubyTreasureModule.Routes(LocalTournamentModule.Routes(LocalDungeonSettlementModule.Routes(
                LocalDungeonDropsModule.Routes(LocalDungeonCombatModule.Routes(routes,quests),pickup,
                    services.GetRequiredService<LocalGmOperatorService>()),quests)));
            routes=questModule.StoryRoutes(routes,services.GetRequiredService<ILocalDungeonCatalog>());
        }
        if(delegatedCombat)routes=LocalDungeonSpecialRewardsModule.Routes(routes);
        if(delegatedCombat)
        {
            services.GetRequiredService<LocalPvfItemTemplates>().Prepare([490015886,490015887]);
            routes=LocalWeiyangModule.Routes(routes,services.GetService<LocalPartyWorld>());
            routes=routes.Concat(LocalMythConversionModule.Routes());
            routes=routes.Concat(LocalOzmaCompoundModule.Routes());
            routes=LocalRaidItemModule.Routes(routes);
            var talismans=services.GetRequiredService<LocalPvfItemTemplates>().Talismans;
            routes=LocalTalismanModule.Routes(routes,id=>talismans.Box(id) is not null,services.GetRequiredService<LocalCommerceCatalog>().EnsureGiftBox);
            routes=LocalCollectBoxModule.Routes(routes);
            routes=LocalExpertJobModule.Routes(routes,services.GetRequiredService<LocalPvfItemTemplates>().ExpertJobs,quests,services.GetService<LocalPartyWorld>());
        }
        if(delegatedCombat)routes=LocalAbaddonModule.Routes(routes);
        if(delegatedCombat)routes=LocalLostLandModule.Routes(routes,quests,services.GetService<LocalPartyWorld>(),
            services.GetRequiredService<LocalGmOperatorService>());
        if(delegatedCombat)routes=LocalValleyTowerModule.Routes(routes,quests,services.GetService<LocalPartyWorld>(),
            services.GetRequiredService<LocalGmOperatorService>());
        routes=routes.Concat(LocalRaidModule.Routes(quests)).Concat(LocalRaidCardsModule.Routes()).Concat(LocalRaidAuctionModule.Routes());
        if(delegatedCombat)routes=routes.Concat(LocalRaidTrophyModule.Routes());
        var gmItems=new LocalGmModule(services.GetRequiredService<LocalGmPolicy>(),
            quests,services.GetRequiredService<LocalPvfItemTemplates>(),services.GetRequiredService<LocalPlayerMailPolicy>(),
            services.GetRequiredService<LocalCommerceCatalog>(),services.GetRequiredService<LocalCashAvatarCatalog>(),services.GetRequiredService<LocalGmApcCatalog>(),
            services.GetRequiredService<LocalEquipmentCraftCatalog>());
        routes=LocalRevivalModule.Routes(routes,quests,services.GetRequiredService<ILocalOculusCatalog>()).Concat(gmItems.Routes());
        routes=routes.Concat(LocalRandomBoxModule.Routes(services.GetRequiredService<LocalGmOperatorService>()));
        routes=routes.Concat(LocalSewingModule.Routes(services.GetRequiredService<LocalGmOperatorService>()));
        routes=routes.Concat(LocalVendingModule.Routes(services.GetRequiredService<LocalGmOperatorService>()));
        routes=routes.Concat(LocalMonsterCardModule.Routes());
        routes=routes.Concat(LocalSelfLoopModule.Routes(()=>services.GetRequiredService<LocalGmOperatorService>().Operations?.AssistEnabled()??true,
            services.GetService<SelfLoopStore>(),gmItems.PrepareItem,
            services.GetRequiredService<LocalGmPolicy>(),services.GetRequiredService<LocalPvfItemTemplates>().GmItemName,
            template=>services.GetRequiredService<LocalEquipmentCraftCatalog>().FindEquipment(template)?.Rarity,quests,
            services.GetRequiredService<LocalShortcutService>()));
        routes=LocalAncientHeroLuckyBoxModule.Routes(routes,services.GetRequiredService<LocalGmOperatorService>());
        routes=LocalFissureWatcherModule.Routes(routes);
        routes=routes.Concat(LocalAdventureModule.Routes(services.GetRequiredService<AdventureResources>().Rules,services.GetService<LocalPartyWorld>()));
        if(delegatedCombat)routes=LocalTagItemModule.Routes(routes,services.GetRequiredService<ILocalTagItemCatalog>(),services.GetService<LocalPartyWorld>(),
            id=>services.GetRequiredService<LocalCommerceCatalog>().PrepareGrantedItem(id,services.GetRequiredService<LocalPvfItemTemplates>()));
        routes=LocalBattlePassModule.Routes(LocalPremiumModule.Routes(routes),()=>services.GetRequiredService<LocalCommerceCatalog>().BattlePass,
            services.GetRequiredService<LocalGuildService>().DailyContribution);
        routes=LocalPrivilegeModule.Routes(routes,id=>services.GetRequiredService<LocalCommerceCatalog>()
            .PrepareGrantedItem(id,services.GetRequiredService<LocalPvfItemTemplates>()),quests:quests,
            rentals:services.GetRequiredService<ILocalPrivilegeRentalCatalog>(),
            prepareItems:ids=>services.GetRequiredService<LocalPvfItemTemplates>().Prepare(ids));
        if(delegatedCombat)routes=LocalRentalModule.Routes(routes,services.GetRequiredService<ILocalRentalCatalog>(),
            id=>services.GetRequiredService<LocalCommerceCatalog>().PrepareGrantedItem(id,services.GetRequiredService<LocalPvfItemTemplates>()));
        if(delegatedCombat)routes=LocalWeddingModule.Routes(routes,services.GetRequiredService<ILocalWeddingCatalog>(),
            ()=>((LocalDungeonCatalog)services.GetRequiredService<ILocalDungeonCatalog>()).Couple);
        routes=LocalAutomaticRepairModule.Routes(routes);
        routes=LocalCharacterServiceModule.Routes(LocalHpMpModule.Routes(routes.Concat(LocalSevenBuffModule.Routes())));
        routes=LocalCrystalContractModule.Routes(routes);
        routes=LocalBuffRegistrationModule.Routes(routes);
        routes=LocalEpicWishModule.Routes(routes);
        routes=LocalAuraSkinModule.SkinUseRoutes(routes,services.GetRequiredService<LocalAuraSkinCatalog>().PreparePet,
            services.GetRequiredService<LocalAuraSkinCatalog>().PrepareAura);
        routes=LocalWeaponSkinModule.Routes(routes,services.GetRequiredService<LocalWeaponSkinCatalog>().Prepare);
        routes=routes.Concat(LocalUniqueAvatarActionModule.Routes(services.GetRequiredService<LocalUniqueAvatarActionCatalog>().Prepare));
        routes=routes.Concat(LocalTeleportModule.AuraRoutes(services.GetRequiredService<LocalPvfItemTemplates>().Teleports.PrepareAura,quests));
        routes=LocalGuildModule.Routes(routes,services.GetService<LocalGuildService>());
        routes=LocalPartyWorldModule.Routes(routes,services.GetService<LocalPartyWorld>());
        routes=questModule.WeddingRoutes(routes);
        routes=LocalRaidModule.Multiplayer(routes,services.GetRequiredService<SqliteStateStore>(),world:services.GetService<LocalPartyWorld>());
        routes=LocalPeriodConnectionModule.Routes(routes);
        routes=LocalFestivalAttendanceModule.Routes(routes);
        routes=LocalSideEventsModule.Routes(routes);
        routes=LocalDailyAttendanceModule.Routes(routes);
        if(delegatedCombat)routes=LocalEvildomWarModule.Routes(routes,services.GetService<LocalPartyWorld>());
        if(delegatedCombat)routes=LocalExileModule.Routes(routes,services.GetService<LocalPartyWorld>());
        if(delegatedCombat)routes=LocalSemiRaidLobbyModule.Routes(LocalBlackCrowModule.Routes(routes,()=>services.GetRequiredService<Lazy<LocalBlackCrowRules?>>().Value,services.GetService<LocalPartyWorld>()),services.GetService<LocalPartyWorld>(),services.GetService<LocalSemiRaidReconnect>(),services.GetRequiredService<ILocalAssetsStore>());
        if(delegatedCombat)
        {
            routes=LocalEmpireArenaModule.Routes(routes);
            routes=routes.Append(LocalHarlemModule.Route(services.GetRequiredService<ILocalDungeonCatalog>(),services.GetRequiredService<ILocalAssetsStore>()));
            routes=LocalAeternaModule.Routes(routes,(LocalDungeonCatalog)services.GetRequiredService<ILocalDungeonCatalog>(),services.GetService<LocalPartyWorld>());
        }
        if(delegatedCombat)routes=LocalBlackCrowEliteModule.Wrap(routes,services.GetService<SqliteStateStore>());
        routes=LocalWeeklyMissionModule.Routes(routes);
        var titleBook=services.GetRequiredService<LocalTitleBookCatalog>();
        if(delegatedCombat)routes=questModule.SoloRoutes(routes,services.GetRequiredService<LocalEntryModule>(),()=>titleBook.Rules);
        var titles=new LocalTitleQuestModule(()=>titleBook.Rules,world:services.GetService<LocalPartyWorld>());
        routes=routes.Concat(LocalMenuModule.Routes(services.GetRequiredService<SqliteStateStore>(),services.GetService<LocalPartyWorld>()));
        routes=routes.Concat(LocalInquiryModule.Routes(services.GetService<LocalPartyWorld>(),(session,character,category)=>titles.Project(session,character,category),
            services.GetRequiredService<SqliteStateStore>()));
        routes=LocalInventoryActionModule.Routes(routes,quests,titles,services.GetRequiredService<SqliteStateStore>(),
            services.GetRequiredService<ILocalInventoryActionCatalog>(),services.GetRequiredService<LocalCommerceCatalog>().AvatarDyes);
        if(delegatedCombat)routes=LocalCountTicketModule.Routes(routes,services.GetRequiredService<ILocalCountTicketCatalog>());
        routes=titles.Observe(routes);
        routes=LocalAvatarPresetModule.Routes(routes);
        routes=services.GetRequiredService<LocalGuildService>().ScrollRoutes(routes);
        routes=services.GetRequiredService<LocalGuildService>().FestivalRoutes(routes,services.GetRequiredService<ILocalQuestCatalog>());
        routes=LocalFavorModule.Routes(routes);
        routes=LocalWeeklyPanelModule.Routes(routes);
        routes=LocalMoodModule.Routes(routes,services.GetService<LocalPartyWorld>(),titles);
        LocalMileageLedger.Store=services.GetService<SqliteStateStore>();
        routes=LocalNativeGapModule.Routes(LocalPartyDungeonModule.Routes(NativeFinishedModule.Routes(LocalTutorialModule.Routes(LocalInventoryAcquisitionModule.Routes(LocalPetCareModule.Routes(LocalCommerceModule.WithCatalog(LocalFateBoxModule.Routes(LocalFateModule.Routes(routes,services.GetRequiredService<ILocalFateCatalog>(),services.GetRequiredService<LocalCommerceCatalog>().BattlePassSchedule,mining:true),
            services.GetRequiredService<ILocalFateCatalog>(),services.GetRequiredService<ILocalFateRewardBoxCatalog>()),services.GetRequiredService<ILocalCommerceCatalog>()),services.GetRequiredService<LocalCommerceCatalog>().PetCare))),
            ()=>services.GetRequiredService<LocalCommerceCatalog>().BattlePass,services.GetRequiredService<LocalCommerceCatalog>().BattlePassSchedule,services.GetRequiredService<SqliteStateStore>(),titles,
            supportStore:services.GetRequiredService<SqliteStateStore>(),quests:quests,documents:services.GetRequiredService<SqliteStateStore>()),services.GetService<LocalPartyWorld>()),
            services.GetService<SqliteStateStore>(),titles);
        if(delegatedCombat)routes=LocalAeternaModule.Collect(routes,(LocalDungeonCatalog)services.GetRequiredService<ILocalDungeonCatalog>());
        routes=LocalBladeFestivalModule.Routes(routes);
        routes=LocalPcRoomModule.Routes(routes);
        routes=LocalGoldenDustModule.Routes(routes);
        routes=LocalJoustModule.Routes(routes);
        routes=LocalFestivalModule.Routes(routes);
        routes=LocalDanjinModule.Routes(routes);
        routes=LocalElfFestivalModule.Routes(routes,services.GetRequiredService<PvfResourceProvider>(),services.GetService<LocalPartyWorld>());
        routes=LocalNeoDimensionModule.Routes(routes);
        routes=LocalSideEventsModule.AfterHandshake(routes);
        routes=LocalMockBattleModule.Routes(routes);
        routes=LocalMockBattleDungeonModule.Routes(routes,services.GetRequiredService<PvfResourceProvider>(),services.GetService<LocalPartyWorld>());
        routes=LocalRoadModule.Routes(routes,services.GetRequiredService<PvfResourceProvider>(),services.GetService<LocalPartyWorld>());
        routes=services.GetRequiredService<LocalGuildService>().DonationRoutes(routes);
        routes=LocalDropBuffIconModule.Routes(routes);
        var itemNames=new System.Collections.Concurrent.ConcurrentDictionary<uint,string?>();
        return LocalItemGainNoticeModule.Routes(routes,id=>itemNames.GetOrAdd(id,services.GetRequiredService<LocalPvfItemTemplates>().GmItemName));
    }
    private static LocalGmExecutor GmExecutor(IServiceProvider services,ICommandExecutor inner,bool delegatedCombat)
        =>new(services.GetRequiredService<ILocalAssetsStore>(),services.GetRequiredService<ILocalQuestCatalog>(),
            services.GetRequiredService<LocalPvfItemTemplates>().GetGm,services.GetRequiredService<LocalGmPolicy>(),inner,
            services.GetRequiredService<LocalCommerceCatalog>().FindGmSpecialItem,services.GetRequiredService<LocalGmApcCatalog>().Get,
            delegatedCombat,progression:services.GetRequiredService<ILocalProgressionCatalog>(),skills:services.GetRequiredService<ILocalSkillCatalog>(),
            enchantLevels:id=>services.GetRequiredService<LocalEquipmentCraftCatalog>().FindEnchant(id)?.UpgradeLevels)
            {SelfLoop=services.GetService<SelfLoopStore>()};
    private static ICommandExecutor GameplayExecutor(IServiceProvider services,bool delegatedCombat)
    {
        var assets=services.GetRequiredService<ILocalAssetsStore>();
        var titleBook=services.GetRequiredService<LocalTitleBookCatalog>();
        ICommandExecutor executor=new LocalEntryExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalCharacterTemplates>(),services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalOculusCatalog>(),
            delegatedCombat?new LocalOzmaGuide(services.GetRequiredService<ILocalDungeonCatalog>(),services.GetRequiredService<LocalGmPolicy>()):null,
            id=>services.GetRequiredService<LocalGuildService>().IsMember(id));
        var quests=services.GetRequiredService<ILocalQuestCatalog>();
        var progression=services.GetRequiredService<ILocalProgressionCatalog>();
        var luck=delegatedCombat?services.GetRequiredService<ILocalDungeonDropCatalog>().LuckPolicy:null;
        executor=new LocalDungeonExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalDungeonCatalog>(),executor,assets,quests,delegatedCombat,luck);
        if(luck is not null)executor=new LocalDungeonLuckExecutor(assets,luck,executor);
        if(delegatedCombat)
        {
            executor=new LocalWeiyangExecutor(services.GetRequiredService<SqliteStateStore>(),
                services.GetRequiredService<Lazy<LocalWeiyangRules?>>().Value,executor,services.GetRequiredService<ILocalTownRoutes>());
            executor=new LocalWeiyangCraftExecutor(services.GetRequiredService<SqliteStateStore>(),
                services.GetRequiredService<ILocalItemTemplates>(),executor,()=>services.GetRequiredService<Lazy<LocalWeiyangRules?>>().Value);
            executor=new LocalMythConversionExecutor(services.GetRequiredService<SqliteStateStore>(),new LocalMythConversionCatalog(
                services.GetRequiredService<PvfResourceProvider>(),services.GetRequiredService<LocalPvfItemTemplates>(),
                services.GetRequiredService<LocalOculusBossEquipmentCatalog>()),executor);
            executor=new LocalOzmaCompoundExecutor(services.GetRequiredService<SqliteStateStore>(),
                new LocalOzmaCompoundCatalog(services.GetRequiredService<LocalPvfItemTemplates>()),executor);
            services.GetRequiredService<LocalPvfItemTemplates>().Prepare([LocalTagItemRules.Creation]);
            var weddingFacts=new LocalActivityCatalog(services.GetRequiredService<PvfResourceProvider>(),services.GetRequiredService<LocalEquipmentCraftCatalog>());
            executor=new LocalWeddingExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalWeddingCatalog>(),id=>
            {
                services.GetRequiredService<LocalCommerceCatalog>().PrepareGrantedItem(id,services.GetRequiredService<LocalPvfItemTemplates>());
                return services.GetRequiredService<ILocalItemTemplates>().Get(id);
            },(dungeon,level)=>weddingFacts.Recommended(dungeon,level),executor);
            executor=new LocalRentalExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalRentalCatalog>(),
                services.GetRequiredService<ILocalItemTemplates>(),executor);
            executor=new LocalTagItemExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalTagItemCatalog>(),
                ()=>services.GetRequiredService<LocalCommerceCatalog>().BattlePass,()=>services.GetRequiredService<ILocalCommerceCatalog>().AccountCargo,
                services.GetRequiredService<ILocalItemTemplates>(),executor);
            executor=new LocalCountTicketExecutor(assets,services.GetRequiredService<ILocalCountTicketCatalog>(),
                services.GetRequiredService<ILocalDungeonSpecialRewardCatalog>().DailyLimit,executor);
            executor=new LocalRaidItemExecutor(assets,new LocalRaidItemCatalog(services.GetRequiredService<PvfResourceProvider>(),
                services.GetRequiredService<LocalPvfItemTemplates>()),executor);
            executor=new LocalTalismanExecutor(services.GetRequiredService<SqliteStateStore>(),
                services.GetRequiredService<LocalPvfItemTemplates>().Talismans,executor);
            executor=new LocalCollectBoxExecutor(services.GetRequiredService<SqliteStateStore>(),
                new(()=>LocalCollectBoxCatalog.Load(services.GetRequiredService<PvfResourceProvider>())),executor);
            var expertTemplates=services.GetRequiredService<LocalPvfItemTemplates>();
            executor=new LocalExpertJobExecutor(assets,expertTemplates.ExpertJobs,services.GetRequiredService<LocalEquipmentCraftCatalog>(),
                id=>{expertTemplates.PrepareGm(id);return expertTemplates.GetGm(id);},services.GetRequiredService<LocalCommerceCatalog>().RequireDisassembly,executor,
                pieces:services.GetRequiredService<LocalCommerceCatalog>().DisassemblyPieces);
            executor=new LocalEvildomWarExecutor(services.GetRequiredService<Lazy<LocalEvildomWarRules?>>().Value,executor,
                store:assets,templates:services.GetRequiredService<ILocalItemTemplates>());
            executor=new LocalExileTicketExecutor(services.GetRequiredService<Lazy<LocalExileRules?>>().Value,assets,executor);
            executor=new LocalExileExecutor(services.GetRequiredService<Lazy<LocalExileRules?>>().Value,executor,store:assets,
                templates:services.GetRequiredService<ILocalItemTemplates>());
            executor=new LocalSemiRaidReconnectExecutor(assets,services.GetRequiredService<Lazy<LocalExileRules?>>().Value,
                services.GetRequiredService<Lazy<LocalEvildomWarRules?>>().Value,services.GetRequiredService<Lazy<LocalBlackCrowRules?>>().Value,executor);
            executor=new LocalEmpireArenaExecutor(assets,executor,services.GetRequiredService<LocalPvfItemTemplates>());
            executor=new LocalSemiRaidRetryExecutor(assets,services.GetRequiredService<ILocalItemTemplates>(),executor);
            executor=new LocalDungeonCombatExecutor(assets,quests,progression,services.GetRequiredService<ILocalDungeonExperienceCatalog>(),
                executor,true,services.GetRequiredService<ILocalDungeonDropCatalog>(),services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalItemTemplates>().Get,
                materialDrops:services.GetRequiredService<ILocalAwakeningMaterialDropCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),
                oculusEquipment:services.GetRequiredService<ILocalOculusBossEquipmentCatalog>(),legacyOculusRewards:true,
                enableServerQuestDropRolls:true,nativeDropOnly:false,
                objectDrops:services.GetRequiredService<ILocalDungeonObjectDropCatalog>(),
                petGrowth:services.GetRequiredService<LocalCommerceCatalog>().PetGrowth,
                exile:services.GetRequiredService<Lazy<LocalExileRules?>>().Value);
            executor=new LocalDungeonPickupExecutor(assets,executor,isWhite:titleBook.Inventory.IsWhite,
                talismans:services.GetRequiredService<LocalPvfItemTemplates>().Talismans);
        }
        executor=new LocalAssetsExecutor(assets,executor,services.GetRequiredService<ILocalItemTemplates>(),services.GetRequiredService<LocalInventorySortCatalog>());
        executor=new LocalLotteryExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>(),executor,towns:services.GetRequiredService<ILocalTownRoutes>());
        executor=new LocalQualityBoxExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().QualityBoxes,executor);
        executor=new LocalAutumnTitleUpgradeExecutor(assets,services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalAvatarAbilityChangeExecutor(assets,new LocalAvatarAbilityChangeSkillCatalog(
            services.GetRequiredService<LocalCommerceCatalog>().AvatarAbilityChanges,services.GetRequiredService<ILocalSkillCatalog>()),executor);
        executor=new LocalEquipmentDurabilityExecutor(assets,executor);
        executor=new LocalSpecialAssetsExecutor(assets,executor,services.GetRequiredService<LocalAvatarCloneCatalog>());
        executor=new LocalSkillsExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalProgressionCatalog>(),executor,quests:quests,delegatedCombat:delegatedCombat);
        executor=new LocalDuelTrainingSkillsExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),quests,executor,delegatedCombat);
        executor=new LocalClassChangeExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),progression,executor);
        executor=new LocalClassTicketExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().FindClassTicket,
            services.GetRequiredService<ILocalSkillCatalog>(),progression,quests,services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalQuestsExecutor(assets,services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalProgressionCatalog>(),services.GetRequiredService<ILocalItemTemplates>().Get,executor,services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalSkillCatalog>(),delegatedCombat,
            catalystWeapon:services.GetRequiredService<LocalPvfItemTemplates>().IsCatalystWeapon,
            specials:id=>{var products=services.GetRequiredService<LocalCommerceCatalog>();products.PrepareGmSpecialItem(id);return products.FindGmSpecialItem(id);});
        executor=new LocalDuelTrainingManualExecutor(assets,quests,services.GetRequiredService<ILocalItemTemplates>().Get,executor,delegatedCombat);
        executor=new LocalQuestAnswerExecutor(assets,services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalCommunicatorExecutor(assets,services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalTeleportExecutor(assets,services.GetRequiredService<ILocalTeleportCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalQuestTicketExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().FindQuestTicket,
            (ILocalQuestTicketCatalog)quests,services.GetRequiredService<ILocalSkillCatalog>(),progression,
            services.GetRequiredService<ILocalItemTemplates>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalLevel100CapsuleExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().FindLevelCapsule,
            services.GetRequiredService<ILocalSkillCatalog>(),progression,services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalCommerceExecutor(assets,services.GetRequiredService<ILocalCommerceCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),executor,
            services.GetRequiredService<ILocalCashAvatarCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),skills:services.GetRequiredService<ILocalSkillCatalog>())
            {WeiyangData=()=>services.GetRequiredService<Lazy<LocalWeiyangRules?>>().Value?.Data,
                TalismanCatalog=services.GetRequiredService<LocalPvfItemTemplates>().Talismans};
        executor=new LocalCharacterOrderExecutor((ILocalCharacterOrderStore)assets,executor);
        executor=new LocalCharacterRenameExecutor(assets,services.GetRequiredService<ILocalEntryStore>(),
            (ILocalCharacterRenameStore)assets,services.GetRequiredService<LocalPvfCharacterRenameCatalog>(),executor,
            services.GetRequiredService<ILocalTownRoutes>());
        executor=new LocalEquipmentCraftExecutor(assets,services.GetRequiredService<ILocalEquipmentCraftCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),executor,buffs:services.GetRequiredService<LocalGuildService>().CraftBuffs);
        executor=new LocalBlackCrowRemodelExecutor(assets,services.GetRequiredService<ILocalEquipmentCraftCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalCargoStageGiftExecutor(assets,services.GetRequiredService<LocalPvfCargoStageGiftCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalContainerCouponExecutor(assets,services.GetRequiredService<LocalPvfContainerCouponCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalAvatarDyeExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().AvatarDyes,executor);
        executor=new LocalAuraSkinExecutor(assets,services.GetRequiredService<LocalAuraSkinCatalog>(),executor,
            towns:services.GetRequiredService<ILocalTownRoutes>());
        executor=new LocalWeaponSkinExecutor(services.GetRequiredService<SqliteStateStore>(),executor);
        executor=new LocalAvatarConversionExecutor(assets,services.GetRequiredService<LocalAvatarConversionCatalog>(),executor);
        executor=new LocalAvatarCompoundExecutor(assets,services.GetRequiredService<LocalAvatarCompoundCatalog>(),executor);
        executor=new LocalAbsoluteAvatarExecutor(assets,services.GetRequiredService<LocalAbsoluteAvatarCatalog>(),executor);
        executor=new LocalAvatarDisassemblyExecutor(assets,services.GetRequiredService<LocalAvatarDisassemblyCatalog>(),executor);
        executor=new LocalAvatarDrillExecutor(assets,services.GetRequiredService<LocalAvatarDrillCatalog>(),executor);
        executor=new LocalEmblemExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        executor=new LocalInventoryActionExecutor(assets,services.GetRequiredService<ILocalInventoryActionCatalog>(),executor);
        executor=new LocalEmblemCompoundExecutor(assets,services.GetRequiredService<LocalEmblemCompoundCatalog>(),executor,buffs:services.GetRequiredService<LocalGuildService>().CraftBuffs);
        executor=new LocalEquipmentEmblemExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        executor=new LocalEquipmentSocketExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        executor=new LocalUniqueAvatarExecutor(assets,services.GetRequiredService<LocalUniqueAvatarCatalog>(),executor);
        executor=new LocalPetHatchExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetHatches,executor);
        executor=new LocalEquipmentChangeExecutor(assets,new LocalEquipmentChangeCatalog(services.GetRequiredService<PvfResourceProvider>(),services.GetRequiredService<LocalPvfItemTemplates>()),executor);
        executor=new LocalPetChangeExecutor(assets,services.GetRequiredService<LocalPetChangeCatalog>(),executor);
        executor=new LocalPetRenameExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetRenames,executor);
        executor=new LocalRandomBoxExecutor(assets,services.GetRequiredService<LocalPvfRandomBoxCatalog>(),executor);
        executor=new LocalSewingExecutor(assets,services.GetRequiredService<LocalSewingCatalog>(),executor);
        executor=new LocalDanjinExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<LocalDanjinCatalog>(),executor);
        executor=new LocalElfFestivalExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<LocalPvfItemTemplates>().GetGm,executor);
        executor=new LocalNeoDimensionExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalItemTemplates>(),executor,
            LocalNeoDimensionResources.Available(services.GetRequiredService<PvfResourceProvider>()));
        executor=new LocalRoadExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<LocalDanjinCatalog>(),services.GetRequiredService<LocalPvfItemTemplates>().Talismans,executor);
        executor=new LocalMoodExecutor(services.GetRequiredService<SqliteStateStore>(),()=>titleBook.Rules,executor);
        executor=new LocalWeeklyPanelExecutor(services.GetRequiredService<SqliteStateStore>(),
            new(()=>LocalWeeklyPanelCatalog.Defaults(services.GetRequiredService<PvfResourceProvider>())),executor);
        executor=new LocalFavorExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<Lazy<LocalFavorRules>>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalVendingExecutor(assets,services.GetRequiredService<LocalVendingCatalog>().Find,
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalMonsterCardExecutor(assets,services.GetRequiredService<LocalMonsterCardCatalog>(),executor);
        executor=new LocalAncientHeroLuckyBoxExecutor(assets,services.GetRequiredService<LocalPvfAncientHeroLuckyBoxCatalog>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalAutomaticRepairExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>(),executor);
        executor=new LocalSevenBuffExecutor(assets,executor);
        executor=new LocalCrystalContractExecutor(assets,executor);
        executor=new LocalBuffRegistrationExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),executor);
        executor=new LocalEpicWishExecutor(assets,executor);
        executor=new LocalCompanionSettingsExecutor(assets,executor);
        executor=new LocalBattlePassExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().BattlePass,services.GetRequiredService<ILocalItemTemplates>(),executor,
            guildContribution:services.GetRequiredService<LocalGuildService>().DailyContribution);
        executor=new LocalPrivilegeExecutor(assets,services.GetRequiredService<ILocalItemTemplates>(),executor,
            rentals:services.GetRequiredService<ILocalPrivilegeRentalCatalog>());
        executor=new LocalHpMpRecoveryExecutor(assets,executor);
        executor=new LocalPotionExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),executor,clientDelegatedCombatEnabled:delegatedCombat,
            guildMember:id=>services.GetService<LocalGuildService>()?.IsMember(id)==true);
        executor=new LocalPetCareExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetCare,executor);
        executor=new LocalDisguiseExecutor(assets,services.GetRequiredService<LocalDisguiseCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalUniqueAvatarActionExecutor(assets,services.GetRequiredService<LocalUniqueAvatarActionCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalMileageExecutor(assets,services.GetRequiredService<LocalMileageCatalog>(),services.GetRequiredService<LocalPvfItemTemplates>().GetGm,
            services.GetRequiredService<LocalCommerceCatalog>().FindGmSpecialItem,executor);
        executor=new LocalGuildFeeExecutor(assets,executor);
        executor=new LocalGuildCargoExecutor(assets,executor);
        executor=new LocalGuildScrollExecutor(services.GetRequiredService<SqliteStateStore>(),executor);
        executor=new LocalGuildFestivalExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<LocalPvfItemTemplates>().GetGm,executor);
        executor=new LocalGuildBookExecutor(assets,id=>services.GetRequiredService<LocalGuildService>().CanGainExperience(id),executor);
        executor=new LocalAvatarPresetExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>().GetAvatarPresetTicket,executor);
        executor=new LocalWatcherBoxExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>().GetWatcherBox,executor);
        executor=new LocalFatigueItemExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalExperienceItemExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),progression,
            services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalLevelTicketExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),(ILocalQuestTicketCatalog)quests,
            progression,services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalPlayerMailExecutor(services.GetRequiredService<ILocalPlayerMailStore>(),services.GetRequiredService<ILocalPlayerMailPolicy>(),executor);
        executor=new LocalTradeExecutor(assets,executor);
        executor=new LocalAuctionExecutor(services.GetRequiredService<SqliteStateStore>(),executor);
        executor=new LocalRevivalExecutor(assets,executor);
        executor=new LocalWiseDnfLifeExecutor(services.GetRequiredService<SqliteStateStore>(),assets,
            services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalBurningFatigueExecutor(assets,executor);
        executor=new LocalPeriodConnectionExecutor(services.GetRequiredService<SqliteStateStore>(),assets,
            services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalBladeFestivalExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalGoldenDustExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalJoustExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalPcRoomExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalProperDungeonExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalFestivalAttendanceExecutor(services.GetRequiredService<SqliteStateStore>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalSideEventsExecutor(services.GetRequiredService<SqliteStateStore>(),assets,services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalMockBattleExecutor(services.GetRequiredService<SqliteStateStore>(),assets,services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalMiningExecutor(services.GetRequiredService<SqliteStateStore>(),assets,
            services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalFissureWatcherExecutor(services.GetRequiredService<SqliteStateStore>(),assets,
            services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalWeeklyMissionExecutor(services.GetRequiredService<SqliteStateStore>(),assets,
            services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalDailyAttendanceExecutor(assets,executor,services.GetRequiredService<ILocalItemTemplates>());
        if(delegatedCombat)executor=new LocalAeternaExecutor(services.GetRequiredService<SqliteStateStore>(),assets,
            ()=>((LocalDungeonCatalog)services.GetRequiredService<ILocalDungeonCatalog>()).Expedition.Rules,
            id=>{var items=services.GetRequiredService<LocalPvfItemTemplates>();items.PrepareGm(id);return items.GetGm(id);},
            services.GetRequiredService<LocalPvfItemTemplates>().GmItemName,executor);
        if(delegatedCombat)executor=new LocalDungeonSettlementExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,executor,
            cardRewards:services.GetRequiredService<ILocalDungeonCardRewardCatalog>(),
            paidCardRewards:services.GetRequiredService<ILocalDungeonPaidCardRewardCatalog>(),
            services.GetRequiredService<ILocalDungeonSpecialRewardCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),
            oculusRewards:services.GetRequiredService<ILocalOculusRewardCatalog>(),
            completionRewards:services.GetRequiredService<ILocalDungeonCompletionRewardCatalog>(),luck:luck,
            clearExperience:services.GetRequiredService<LocalDungeonExperienceCatalog>(),progression:progression,
            skills:services.GetRequiredService<ILocalSkillCatalog>());
        if(delegatedCombat)executor=new LocalBlackCrowExecutor(services.GetRequiredService<Lazy<LocalBlackCrowRules?>>().Value,
            new LocalSemiRaidLobbyExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalTownRoutes>(),executor),
            store:assets,templates:services.GetRequiredService<ILocalItemTemplates>());
        if(delegatedCombat)executor=new LocalTournamentExitExecutor(assets,new LocalTournamentExecutor(assets,services.GetRequiredService<ILocalItemTemplates>(),executor));
        if(delegatedCombat)executor=new LocalDungeonSpecialRewardCountExecutor(assets,services.GetRequiredService<ILocalDungeonSpecialRewardCatalog>(),executor,
            oculusRewards:services.GetRequiredService<ILocalOculusRewardCatalog>(),exile:services.GetRequiredService<Lazy<LocalExileRules?>>().Value,
            blackCrow:services.GetRequiredService<Lazy<LocalBlackCrowRules?>>().Value);
        if(delegatedCombat)executor=new LocalRubyTreasureExecutor(assets,services.GetRequiredService<ILocalDungeonCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=GmExecutor(services,executor,delegatedCombat);
        executor=new LocalFateExecutor(assets,services.GetRequiredService<ILocalFateCatalog>(),executor,quests:quests);
        executor=new LocalFateBoxExecutor(assets,services.GetRequiredService<ILocalFateCatalog>(),executor,
            services.GetRequiredService<ILocalFateRewardBoxCatalog>());
        executor=new LocalSupportExecutor(services.GetRequiredService<SqliteStateStore>(),assets,
            services.GetRequiredService<LocalPvfItemTemplates>().SupportRewards,executor,
            attendance:services.GetRequiredService<LocalPvfItemTemplates>().AttendanceRewards,
            dungeonRewards:services.GetRequiredService<LocalPvfItemTemplates>().ReturnDungeonRewards);
        executor=new LocalAdventureExecutor(services.GetRequiredService<SqliteStateStore>(),
            services.GetRequiredService<AdventureResources>().Rules,executor,
            progression:services.GetRequiredService<ILocalProgressionCatalog>(),
            skills:services.GetRequiredService<ILocalSkillCatalog>());
        executor=new LocalFateExchangeExecutor(assets,services.GetRequiredService<ILocalFateExchangeCatalog>(),executor);
        executor=new LocalArcadeExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalArcadeCatalog>(),executor,delegatedCombat,services.GetRequiredService<ILocalQuestCatalog>());
        executor=new LocalDuelComboExecutor(assets,new(()=>LocalDuelComboCatalog.Load(services.GetRequiredService<PvfResourceProvider>())),executor,delegatedCombat);
        executor=new LocalOculusExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalOculusCatalog>(),executor,delegatedCombat,assetsStore:assets);
        if(delegatedCombat)executor=new LocalAbaddonMechanicsExecutor(assets,executor);
        if(delegatedCombat)
        {
            executor=new LocalRaidTrophyExecutor(assets,()=>((LocalDungeonCatalog)services.GetRequiredService<ILocalDungeonCatalog>()).Trophies,executor);
            var islandItems=services.GetRequiredService<LocalPvfItemTemplates>();
            executor=new LocalLostLandExecutor(assets,quests,islandItems.Get,islandItems.LostLandChests,executor,
                drawingRecipe:islandItems.DrawingRecipe,drawingRejection:islandItems.DrawingRejection);
        }
        if(delegatedCombat)executor=new LocalValleyTowerExecutor(assets,quests,services.GetRequiredService<ILocalItemTemplates>().Get,executor,
            altarPrizes:services.GetRequiredService<LocalAltarPrizeCatalog>());
        executor=new LocalTutorialExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,services.GetRequiredService<ILocalTutorialCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalTitleQuestExecutor(assets,executor,()=>titleBook.Rules,titleBook.Inventory.Apply);
        var gameplay=new ChannelEntryExecutor(new LocalMailboxPresentationExecutor(executor));
        RouteRegistry.DescribeExecutors(gameplay);
        return gameplay;
    }
}
internal sealed class FoundationService(TcpServer server,IStateStore store,IResourceProvider resources,
    IHostApplicationLifetime lifetime,ILogger log,string probe,string stopFile,ICounterStore? counterStore,IAdjustmentStore? adjustmentStore,
    ILocalEntryStore? localStore,LocalCharacterTemplates? templates,string root,LocalTownRoutes? towns=null,
    ILocalDungeonCatalog? dungeons=null,LocalSkillCatalog? skills=null,LocalProgressionCatalog? progression=null,
    LocalQuestCatalog? quests=null,LocalCommerceCatalog? commerce=null,LocalPvfItemTemplates? items=null,RuntimeLogging? runtimeLog=null,
    LocalDungeonExperienceCatalog? dungeonExperience=null,LocalDungeonDropCatalog? dungeonDrops=null,
    LocalAwakeningMaterialDropCatalog? awakeningMaterials=null,
    LocalOculusBossEquipmentCatalog? oculusEquipment=null,
    LocalDungeonCardRewardCatalog? cardRewards=null,LocalDungeonPaidCardRewardCatalog? paidCardRewards=null,
    LocalGhentPremiumCardRewardCatalog? challengePaidCardRewards=null,
    LocalPlayerMailPolicy? mailPolicy=null,LocalCashAvatarCatalog? cashAvatars=null,
    LocalFateCatalog? fate=null,LocalFateExchangeCatalog? fateExchange=null,LocalFateRewardBoxCatalog? fateRewardBoxes=null,
    LocalArcadeCatalog? arcade=null,LocalEquipmentCraftCatalog? equipmentCraft=null,LocalGhentSpecialRewardCatalog? ghentSpecial=null,
    LocalOculusCatalog? oculus=null,LocalOculusRewardCatalog? oculusRewards=null,bool localGmCommands=false,
    LocalPvfRandomBoxCatalog? randomBoxes=null,LocalPvfAncientHeroLuckyBoxCatalog? ancientHeroLuckyBoxes=null,
    LocalAltarPrizeCatalog? altarPrizes=null,LocalDisguiseCatalog? disguises=null,LocalPvfCharacterRenameCatalog? characterRenames=null,
    LocalPvfCargoStageGiftCatalog? cargoStageGifts=null,
    LocalWisdomEquipmentCatalog? wisdomEquipment=null,LocalTutorialCatalog? tutorials=null,LocalVendingCatalog? vending=null,LocalGuildService? scrollGuilds=null,
    LocalTitleBookCatalog? titleBook=null) : IHostedService
{
    private readonly CancellationTokenSource _watchStop=new();
    private Task _watch=Task.CompletedTask;
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var startupClock=System.Diagnostics.Stopwatch.StartNew();
        double previousPhase=0;
        long previousAllocation=GC.GetTotalAllocatedBytes();
        int previousGen0=GC.CollectionCount(0),previousGen1=GC.CollectionCount(1),previousGen2=GC.CollectionCount(2);
        void Phase(string name)
        {
            double total=startupClock.Elapsed.TotalMilliseconds;
            long allocated=GC.GetTotalAllocatedBytes();
            int gen0=GC.CollectionCount(0),gen1=GC.CollectionCount(1),gen2=GC.CollectionCount(2);
            log.LogInformation("StartupPhase Phase={Phase} Milliseconds={Milliseconds} TotalMilliseconds={TotalMilliseconds} AllocatedBytes={AllocatedBytes} Gen0={Gen0} Gen1={Gen1} Gen2={Gen2}",
                name,Math.Round(total-previousPhase,2),Math.Round(total,2),allocated-previousAllocation,gen0-previousGen0,gen1-previousGen1,gen2-previousGen2);
            previousPhase=total;previousAllocation=allocated;previousGen0=gen0;previousGen1=gen1;previousGen2=gen2;
        }
        // Optional event catalogs whose content differs from the S9A1 reference PVF
        // are disabled instead of aborting startup. Strict mode keeps the original fail-fast behavior.
        T Optional<T>(string feature,Func<T> work,T fallback)
        {
            if(Serve100.Game.ResourcePins.Strict)return work();
            try{return work();}
            catch(Exception ex) when(ex is InvalidDataException or IOException or InvalidOperationException or KeyNotFoundException)
            {log.LogWarning("OptionalFeatureDisabled Feature={Feature} Reason={Reason}",feature,ex.Message);return fallback;}
        }
        void OptionalRun(string feature,Action work)=>Optional(feature,()=>{work();return 0;},0);
        await store.InitializeAsync(cancellationToken);
        if(store is SqliteStateStore festivalStore)await festivalStore.ReloadFestivalCalendarAsync(cancellationToken);
        Phase("Storage");
        if(counterStore!=null)
        {await counterStore.InitializeCounterAsync(cancellationToken);log.LogInformation("TestCounterReady Mode=TEST_ONLY FormalGameplay=PENDING");}
        if(adjustmentStore!=null)
        {await adjustmentStore.InitializeAdjustmentAsync(cancellationToken);log.LogInformation("TestSharedBoundaryReady Mode=TEST_ONLY FormalGameplay=PENDING");}
        ResourceProbe result=resources.Probe(probe);log.LogInformation("ResourceReady {Format} {Count} {Path} {Bytes} {Sha256}",result.Format,result.FileCount,result.Path,result.Bytes,result.Sha256);
        Phase("ArchiveAndCacheOpen");
        tutorials?.Prepare();
        Phase("Tutorial");
        if(localStore!=null)
        {
            await localStore.InitializeLocalEntryAsync(cancellationToken);
            if(scrollGuilds!=null&&localStore is SqliteStateStore storage)
                await scrollGuilds.RestoreScrollsAsync(storage,cancellationToken);
            Phase("LocalEntryStorage");
            // These catalogs are read-only and share the thread-safe PVF provider.
            // Prepare them together so a cold start is bounded by the slowest
            // catalog instead of the sum of every independent scan.
            var templateTask=Task.Run(()=>templates!.Prepare(),cancellationToken);
            var townTask=Task.Run(()=>towns!.Prepare(),cancellationToken);
            var questTask=Task.Run(()=>quests!.Prepare(),cancellationToken);
            var arcadeTask=Task.Run(()=>arcade?.Prepare()??0,cancellationToken);
            await Task.WhenAll(templateTask,townTask,questTask,arcadeTask);
            int count=templateTask.Result;
            int townCount=townTask.Result;
            int questCount=questTask.Result;
            int arcadeCount=arcadeTask.Result;
            log.LogInformation("LocalArcadeReady Definitions={Count} CombatSource=ClientDelegated Economy=RewardFree ClientUI=NOT_OBSERVED",arcadeCount);
            Phase("CharactersTownsQuestsArcade");
            ArgumentNullException.ThrowIfNull(commerce);
            // These independent owners only share immutable PVF reads. Commerce does not
            // publish into itemTemplates; its registration stays after this join.
            // Await all on failure too, before host/provider disposal can begin.
            // Fate reads only its own activity resources; the world job joins it where its result is needed.
            var fateTask=Task.Run(()=>fate?.Prepare()??0,cancellationToken);
            int PrepareDefinitions()
            {
                if(oculus is not null)
                {
                    log.LogInformation("LocalOculusResourcesPrepared Modes={Modes} EntryFatigue=SemiRaidResource Lifecycle=PENDING ClientUI=NOT_OBSERVED",oculus.Prepare());
                    if(oculusRewards is not null)
                        log.LogInformation("LocalOculusRewardResourcesPrepared Templates={Templates} Period=RAW Consumption=PENDING ClientUI=NOT_OBSERVED",oculusRewards.Prepare(oculus.Modes));
                }
                Phase("Oculus");
                if(wisdomEquipment is not null)log.LogInformation("LocalWisdomEquipmentPrepared Templates={Templates} WisdomSource={WisdomSource} WisdomEpic={WisdomEpic} WisdomMythic={WisdomMythic} WatcherSource={WatcherSource} WatcherEpic={WatcherEpic} WatcherMythic={WatcherMythic} Denominator={Denominator}",
                    wisdomEquipment.Prepare(),wisdomEquipment.WisdomBase.Source,wisdomEquipment.WisdomBase.Epic,wisdomEquipment.WisdomBase.Mythic,
                    wisdomEquipment.WatcherBase.Source,wisdomEquipment.WatcherBase.Epic,wisdomEquipment.WatcherBase.Mythic,LocalWisdomRules.Denominator);
                Phase("WisdomEquipment");
                int dungeonCount=dungeons is LocalDungeonCatalog preparedCatalog
                    ?preparedCatalog.PreparedDefinitions().Length:dungeons!.Available(2,byte.MaxValue).Length;
                if(dungeons is LocalDungeonCatalog coverage)
                {
                    var report=coverage.EntranceReport;
                    var path=Path.Combine(root,"runtime","logs","pvf-entrances.json");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(report,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
                    log.LogInformation("LocalPvfEntrancesReady Worlds={Worlds} TownGates={Gates} Selectors={Selectors} Added={Added} Mazes={Mazes} Report={Path}",
                        report.Worlds,report.TownGates,report.Selectors,report.Added,report.Mazes,path);
                    foreach(var issue in coverage.UnavailableMainlineMazes)
                        log.LogWarning("LocalMainlineMazeUnavailable Dungeon={Dungeon} Maze={Maze} Reason={Reason}",issue.Dungeon,issue.Maze,issue.Reason);
                }
                Phase("DungeonDefinitions");
                return dungeonCount;
            }
            (int Fate,int Exchange,int Boxes) PrepareWorld()
            {
                int fateLayouts=fateTask.GetAwaiter().GetResult();
                int fateExchangeCount=Optional("FateExchange",()=>fateExchange?.Prepare(fate?.Definition)??0,0);
                int fateRewardBoxCount=Optional("FateRewardBoxes",()=>fateRewardBoxes?.Prepare(fateExchange?.Definition)??0,0);
                Phase("Fate");
                dungeonExperience?.Prepare();
                Phase("DungeonExperience");
                if(dungeonDrops is not null)
                {
                    if(dungeons is not LocalDungeonCatalog preparedDungeons)
                        throw new InvalidOperationException("Ground rewards require the prepared native dungeon definitions");
                    int pool=dungeonDrops.Prepare(preparedDungeons.PreparedDefinitions());
                    log.LogInformation("LocalDungeonDropsReady Policy={Policy} Candidates={Candidates} Unsupported={Unsupported} IndependentRecords={IndependentRecords} IndependentSupported={IndependentSupported} FarmingBossTemplates={FarmingBossTemplates} PvfRewardDungeons={PvfRewardDungeons} PvfRewardGroups={PvfRewardGroups} PvfCompletionDungeons={PvfCompletionDungeons} PvfCompletionGroups={PvfCompletionGroups} IndependentCardEntries={IndependentCardEntries} Hash={Hash} DropParameters=PVFServerParameter WeightModel=sum-positive-pvf-weights;without-replacement CompletionSource=PVF-secretshop-dungeon-npc-and-difficulty-pools ClientUI=NOT_OBSERVED",
                        LocalDungeonDropCatalog.Policy,pool,dungeonDrops.UnsupportedCount,dungeonDrops.IndependentDropRecordCount,dungeonDrops.IndependentDropSupportedRecordCount,dungeonDrops.FarmingBossTemplateCount,dungeonDrops.PvfRewardDungeonCount,dungeonDrops.PvfRewardGroupCount,dungeonDrops.PvfCompletionDungeonCount,dungeonDrops.PvfCompletionGroupCount,dungeonDrops.IndependentCardEntryCount,dungeonDrops.Hash);
                    Phase("DungeonDrops");
                    if(awakeningMaterials is not null)
                    {
                        awakeningMaterials.Prepare(preparedDungeons.PreparedDefinitions(),oculus?.Modes);
                        log.LogInformation("LocalAwakeningMaterialDropsReady Policy={Policy} Hash={Hash} Items={Items} Source=etc/worlddrop.etc+etc/independent_drop.etc ClientUI=NOT_OBSERVED",
                            LocalAwakeningMaterialDropRules.Policy,awakeningMaterials.Hash,awakeningMaterials.PreparedItemCount);
                    }
                    Phase("AwakeningMaterials");
                    if(oculusEquipment is not null)
                        log.LogInformation("LocalOculusBossEquipmentReady Candidates={Candidates} Policy={Policy} EpicRate={EpicRate}/{Denominator} MythicRate={MythicRate}/{Denominator} Source=PVF-Wisdom-pools-with-explicit-fallback-rates ClientUI=NOT_OBSERVED",
                            oculusEquipment.Prepare(),LocalOculusBossEquipmentRules.Policy,LocalOculusBossEquipmentRules.ReferenceEpic,
                            LocalOculusBossEquipmentRules.Denominator,LocalOculusBossEquipmentRules.ReferenceMythic,LocalOculusBossEquipmentRules.Denominator);
                    Phase("OculusEquipment");
                    if(cardRewards is not null)
                        log.LogInformation("LocalFreeCardRewardsReady Levels={Levels} Candidates={Candidates} Unsupported={Unsupported} Policy={Policy} Hash={Hash} Source=itemdropinfo_clearreward.etc ClientUI=NOT_OBSERVED",
                            cardRewards.Prepare(),cardRewards.EquipmentCandidateCount,cardRewards.UnsupportedEquipmentCount,LocalDungeonCardRewardCatalog.Policy,cardRewards.Hash);
                    altarPrizes?.Prepare();
                    Phase("FreeCardRewards");
                    if(paidCardRewards is not null)
                        log.LogInformation("LocalPaidCardRewardsReady Candidates={Candidates} Unsupported={Unsupported} Policy={Policy} Hash={Hash} Source=itemdropinfo_clearreward.etc ClientUI=NOT_OBSERVED",
                            paidCardRewards.Prepare(preparedDungeons.PreparedDefinitions()),paidCardRewards.PoolCount,LocalDungeonPaidCardRewardCatalog.Policy,paidCardRewards.Hash);
                    Phase("PaidCardRewards");
                    if(challengePaidCardRewards is not null)
                        log.LogInformation("LocalChallengePaidCardRewardsReady Templates={Templates} Policy={Policy} Source=dungeonspecialreward.etc;section=dungeon premium card reward challenge;stageRows=1,2 ClientUI=NOT_OBSERVED",
                            challengePaidCardRewards.Prepare(preparedDungeons.PreparedDefinitions()),LocalGhentPremiumCardRewardCatalog.ChallengePolicyPrefix);
                }
                Phase("ChallengeCardRewards");
                return (fateLayouts,fateExchangeCount,fateRewardBoxCount);
            }
            var definitionsTask=Task.Run(PrepareDefinitions,cancellationToken);
            var worldTask=Task.Run(async ()=>{await definitionsTask;return PrepareWorld();},cancellationToken);
            // First C4 restores mood from the title book. First C120 projects quests.
            // Use only shared PVF data here. No player, session, store or wire access.
            var entryTask=Task.Run(()=>
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                int titles=titleBook?.Rules.Length??0;
                log.LogInformation("StartupTask Phase=EntryTitleBook Milliseconds={Milliseconds} Titles={Titles}",
                    Math.Round(timer.Elapsed.TotalMilliseconds,2),titles);
                timer.Restart();
                if(templates!.Get(0) is {} template)
                {
                    var preview=new LocalCharacter(1,0,"Warm",0,100,1,1,template.Stats,38,1,200,240,5,0,template.SourceHash)
                        {Gameplay=template.Gameplay with {Initialized=true}};
                    _=LocalQuestsModule.ProjectionPackets(preview,new LocalAssetsSnapshot(Guid.Empty,1,preview.Id,1,[]),quests!);
                }
                log.LogInformation("StartupTask Phase=EntryQuestProjection Milliseconds={Milliseconds}",
                    Math.Round(timer.Elapsed.TotalMilliseconds,2));
            },cancellationToken);
            var commerceTask=Task.Run(()=>
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                int prepared=commerce!.Prepare();
                log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=WorldAndCommerce",
                    "Commerce",Math.Round(timer.Elapsed.TotalMilliseconds,2));
                return prepared;
            },cancellationToken);
            var characterResourcesTask=Task.Run(()=>
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                byte[] jobs=Enumerable.Range(0,16).Select(i=>(byte)i).Where(job=>templates!.Get(job) is not null).ToArray();
                int prepared=skills!.Prepare(jobs);progression!.Prepare(jobs);
                // 读不进来的技能在游戏里学不了，必须能从日志里看到。
                foreach(var rejected in skills.Unsupported.Values)log.LogWarning("LocalSkillUnsupported {Reason}",rejected);
                log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=WorldAndCommerce",
                    "SkillsAndProgression",Math.Round(timer.Elapsed.TotalMilliseconds,2));
                timer.Restart();
                // These catalogs own their data; item registration stays on the
                // original serial path after all resource jobs have joined.
                OptionalRun("CharacterRenames",()=>characterRenames?.Prepare());OptionalRun("Disguises",()=>disguises?.Prepare());OptionalRun("CargoStageGifts",()=>cargoStageGifts?.Prepare());OptionalRun("CashAvatars",()=>cashAvatars?.Prepare());
                log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=WorldAndCommerce",
                    "SpecialItemsAndCashAvatars",Math.Round(timer.Elapsed.TotalMilliseconds,2));
                return prepared;
            },cancellationToken);
            // Boxes only read prepared roots and PVF data. Their owners finish here beside the world catalogs;
            // item registration stays serial, in its original order, after the join.
            var giftTask=Task.Run(async ()=>
            {
                await commerceTask;
                var timer=System.Diagnostics.Stopwatch.StartNew();
                uint[] existing=localStore is SqliteStateStore sqlite?(await sqlite.ReadOwnedItemTemplateIdsAsync(cancellationToken)).ToArray():[];
                randomBoxes?.Prepare(new uint[]{490708133}.Concat(commerce!.TemplateIds).Concat(existing));
                int lucky=ancientHeroLuckyBoxes?.Prepare(new uint[]{490708135,490018197}.Concat(commerce!.TemplateIds).Concat(existing))??0;
                await definitionsTask;
                // Preparing boxes extends the commerce roots, so the registration pass reuses this exact set.
                uint[] roots=quests!.RewardTemplateIds.Concat(commerce!.TemplateIds).Concat(existing)
                    .Concat(dungeons?.RubyResources?.TreasureIds??[]).Concat(LocalSupportGiftCatalog.TemplateIds).ToArray();
                commerce.PrepareGiftBoxes(roots);
                await characterResourcesTask;
                cashAvatars?.PrepareGiftBoxes(quests.RewardTemplateIds.Concat(commerce.TemplateIds).Concat(existing));
                uint[] avatarRoots=(cashAvatars?.TemplateIds??[]).Concat(commerce.GiftTemplateIds).Concat(commerce.TemplateIds).Concat(existing).ToArray();
                await Task.WhenAll(
                    Task.Run(()=>commerce.PrepareDyes(avatarRoots),cancellationToken),
                    Task.Run(()=>commerce.PrepareAvatarAbilityChanges(avatarRoots),cancellationToken),
                    Task.Run(()=>commerce.PreparePetHatches(existing),cancellationToken),
                    Task.Run(()=>{commerce.PetCare.Prepare(quests.All);commerce.PetGrowth.Prepare();},cancellationToken),
                    Task.Run(()=>commerce.PreparePetRenames(existing),cancellationToken),
                    Task.Run(()=>commerce.PrepareLottery(commerce.TemplateIds.Concat(commerce.GiftTemplateIds).Concat(existing)),cancellationToken));
                log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=WorldAndCommerce",
                    "GiftBoxesAndLottery",Math.Round(timer.Elapsed.TotalMilliseconds,2));
                return (Existing:existing,Lucky:lucky,Roots:roots,Gifts:commerce.GiftTemplateIds.ToArray());
            },cancellationToken);
            await Task.WhenAll(definitionsTask,worldTask,commerceTask,characterResourcesTask,fateTask,entryTask,giftTask);
            int dungeonCount=definitionsTask.Result;
            var (fateLayouts,fateExchangeCount,fateRewardBoxCount)=worldTask.Result;
            int commerceCount=commerceTask.Result;
            Phase("WorldAndCommerceJoin");
            int skillCount=characterResourcesTask.Result;
            // Commerce completed with the independent world preparation above.
            items!.RegisterGiftTemplates(commerce.NpcPurchaseTemplates);
            log.LogInformation("LocalNpcPurchasesReady Templates={Templates} UnsupportedProducts={Unsupported} ClientUI=NOT_OBSERVED",
                commerce.NpcPurchaseTemplates.Length,commerce.ProductGaps.Length);
            foreach(var gap in commerce.ProductGaps)
                log.LogDebug("LocalNpcProductGap Npc={Npc} Shop={Shop} Item={Item} Path={Path} Reason={Reason}",gap.Npc,gap.Shop,gap.Item,gap.Path,gap.Reason);
            Phase("Commerce");
            if(characterRenames is not null)items!.RegisterGiftTemplates(characterRenames.Templates);
            items!.RegisterGiftTemplates(commerce.BattlePassRewardTemplates);
            if(vending is not null)items.RegisterGiftTemplates(vending.Templates);
            if(cargoStageGifts?.Source is {} cargoStageSource)items.RegisterGiftTemplates([cargoStageSource]);
            uint[] existingIds=giftTask.Result.Existing;
            if(randomBoxes is not null)
            {
                items!.RegisterGiftTemplates(randomBoxes.Templates);
            }
            if(ancientHeroLuckyBoxes is not null)
            {
                int luckyBoxCount=giftTask.Result.Lucky;
                items!.RegisterGiftTemplates(ancientHeroLuckyBoxes.Templates);
                foreach(var unavailable in ancientHeroLuckyBoxes.Unavailable)
                    log.LogWarning("LocalAncientHeroLuckyBoxUnavailable Template={Template} Reason={Reason}",unavailable.Key,unavailable.Value);
                log.LogInformation("LocalAncientHeroLuckyBoxReady Sources={Sources} Open=1829 Finish=1830 Query=1831 Gauge=1987 ClientUI=NOT_OBSERVED",luckyBoxCount);
            }
            Phase("SpecialItemsAndCashAvatars");
            int giftBoxes=commerce.PrepareGiftBoxes(giftTask.Result.Roots,items);
            if(resources is PvfResourceProvider supportPvf)OptionalRun("SupportGift",()=>
            {
                items!.PrepareSupportGifts(supportPvf,commerce);
            });
            // 契约道具登记结果只写结构化日志：开礼包时靠登记表把契约折算成账号特权，
            // 登记不全就会留在背包里；不在运行目录落盘额外文件（PR #152 评审意见）。
            try
            {
                var contracts=LocalContractRegistry.Snapshot();
                log.LogInformation("LocalContractsReady Contracts={Contracts} Types={Types} ClientUI=NOT_OBSERVED",
                    contracts.Length,string.Join(',',contracts.Select(c=>c.PremiumType).Distinct().OrderBy(t=>t)));
            }
            catch(Exception contractError){log.LogWarning(contractError,"LocalContractsProbeFailed");}
            Phase("GiftBoxesAndContracts");
            // Support gifts and GM boxes add templates after the shared pass; only those additions are visited here.
            uint[] addedGifts=commerce.GiftTemplateIds.Except(giftTask.Result.Gifts).ToArray();
            if(addedGifts.Length!=0)
            {
                cashAvatars?.PrepareGiftBoxes(addedGifts);
                commerce.PrepareDyes(addedGifts);
                commerce.PrepareAvatarAbilityChanges(addedGifts);
                commerce.PreparePetHatches(addedGifts);
                commerce.PetRenames.Prepare(addedGifts);
            }
            items.RegisterGiftTemplates(commerce.AvatarDyes.SourceTemplates);
            items.RegisterGiftTemplates(commerce.AvatarAbilityChanges.SourceTemplates);
            log.LogInformation("LocalGiftBoxesReady Boxes={Boxes} Templates={Templates} ClientUI=NOT_OBSERVED",giftBoxes,commerce.GiftTemplateIds.Count());
            Phase("GiftDependencies");
            if(dungeonExperience is not null)
            {
                items!.PrepareLostLand();
                items.PrepareDrawings();
                log.LogInformation("LocalDrawingCatalogReady Recipes={Recipes} Groups={Groups}",items.DrawingCatalog.Count,
                    string.Join(',',items.DrawingCatalog.GroupBy(r=>r.Status).OrderBy(g=>g.Key).Select(g=>$"{g.Key}={g.Count()}")));
                Phase("DrawingCatalog");
                if(items.PrepareValleyTowers() is {Length:>0} missing)
                    log.LogWarning("LocalValleyTowerRewardsUnavailable Templates={Templates}",string.Join(',',missing));
            }
            // 建角装备（PVF [create equipment list]）的模板也要在会话前准备好。
            foreach(uint starterId in Enumerable.Range(0,16).SelectMany(job=>templates!.Get((byte)job)?.CreateEquipmentIds??[]).Distinct())
            {
                try{items!.Prepare([starterId]);}
                catch(Exception starterError){log.LogWarning("LocalStarterEquipmentUnavailable Template={Template} Reason={Reason}",starterId,starterError.Message);}
            }
            int itemCount=items!.Prepare(quests!.RewardTemplateIds.Concat(quests.MaterialTemplateIds).Concat(commerce.TemplateIds).Concat(existingIds).Concat(LocalDungeonCatalog.TournamentRewardTemplates)
                .Concat(LocalEpicProduction.Outputs).Concat(dungeons?.RubyResources?.TreasureIds??[]));
            Phase("ItemTemplates");
            if(ghentSpecial is not null)
            {
                if(dungeons is not LocalDungeonCatalog nativeGhent)throw new InvalidOperationException("Ghent special rewards require prepared dungeon definitions");
                int specialItems=ghentSpecial.Prepare(nativeGhent.PreparedDefinitions());
                log.LogInformation("LocalGhentSpecialRewardsReady Templates={Templates} DailyLimit={Limit} Hash={Hash} ClientUI=NOT_OBSERVED",
                    specialItems,ghentSpecial.GhentDailyLimit,ghentSpecial.Hash);
                log.LogInformation("LocalMemoryLandSpecialRewardsReady DailyLimit={Limit} ClientUI=NOT_OBSERVED",
                    ghentSpecial.DailyLimit(LocalDungeonSpecialRewardRules.MemoryLand));
            }
            Phase("SpecialRewards");
            foreach(uint id in quests.RewardTemplateIds.Concat(quests.MaterialTemplateIds).Concat(existingIds).Distinct().Where(id=>items.Get(id) is not null))
                commerce.PreheatItem(id);
            itemCount=items.Prepare(commerce.TemplateIds);
            if(dungeons is LocalDungeonCatalog admissions)
            {
                var definitions=admissions.PreparedDefinitions();
                foreach(uint id in definitions.Select(d=>d.EntryMaterialId)
                    .Concat(definitions.SelectMany(d=>d.Rooms).SelectMany(r=>r.SpecialMaterials).Select(o=>o.Item))
                    .Where(id=>id!=0).Distinct())
                    items.PrepareGm(id);
            }
            items.Prepare([10304532u,10304533u]);
            foreach(uint id in new[]{LocalDarkDimension.TraceReward,LocalDarkDimension.FloorBox,LocalDarkDimension.VictoryBox})items.PrepareGm(id);
            // Event 2585 rewards. PrepareGm reads the PVF common inventory
            // flag; the generic Prepare path does not set it.
            foreach(uint id in LocalWiseDnfLifeRules.RewardTemplates)items.PrepareGm(id);
            // Event 387 sign/accumulated reward boxes: read the intact PVF
            // booster sources without performing their use effect.
            foreach(uint id in LocalPcRoomRules.RewardTemplates)items.PrepareGm(id);
            foreach(uint id in LocalProperDungeonRules.RewardTemplates)items.PrepareGm(id);
            foreach(uint id in LocalDailyAttendanceRules.RewardTemplates)items.PrepareGm(id);
            foreach(uint id in LocalPeriodConnectionRules.RewardTemplates)items.PrepareGm(id);
            if(resources is PvfResourceProvider pvfEvents)
            {
                var stackables=pvfEvents.ReadCommerceIndex("stackable").Entries;
                var equipment=pvfEvents.ReadCommerceIndex("equipment").Entries;
                foreach(uint id in LocalFestivalAttendanceRules.RewardTemplates.Concat(LocalFestivalAttendanceRules.JuiceTemplates)
                    .Concat(LocalFestivalAttendanceRules.MayTemplates).Concat(LocalGuildFestival.Templates).Append(490011648u)
                    .Concat(LocalElfFestival.Templates)
                    .Concat(LocalNeoDimensionRules.RewardTemplates)
                    .Concat(LocalGoldenDustRules.RewardTemplates).Concat(LocalJoustRules.RewardTemplates)
                    .Concat(LocalSideEvents.RewardTemplates)
                    .Concat(LocalBladeFestivalRules.RewardTemplates).Concat(LocalMockBattleExecutor.RewardTemplates).Distinct())
                    if(stackables.ContainsKey(id)||equipment.ContainsKey(id))items.PrepareGm(id);
            }
            // 司南碎片在 PVF 里进账号通用栏，商店也按这个定义登记；用普通 Prepare 会登记成背包物品并与商店冲突。
            foreach(uint id in LocalWeiyangReturn.Fragments)items.PrepareGm(id);
            foreach(uint id in LocalMiningFurnace.RewardIds.Concat([490023731u,490023732u,LocalMiningState.Coin]))items.PrepareGm(id);
            // Event 143 rewards are PVF gift items with a clamped resource
            // deadline; PrepareGm keeps that creation policy.
            foreach(uint id in LocalFissureWatcherRules.RewardTemplates)items.PrepareGm(id);
            // 活动 2615 奖励箱同样按 PVF 礼包物品创建。
            foreach(uint id in LocalWeeklyMissionRules.RewardTemplates)items.PrepareGm(id);
            // 金秋称号升阶器的目标不一定已入包，启动时一并准备四组来源与结果模板。
            items.PrepareGm(LocalAutumnTitleUpgrade.Cube);
            for(uint source=400330397;source<=400330400;source++)
            {
                items.PrepareGm(source);
                items.PrepareGm(LocalAutumnTitleUpgrade.ResultId(source));
            }
            int lotteries=commerce.PrepareLottery(commerce.TemplateIds.Concat(commerce.GiftTemplateIds).Concat(existingIds),items);
            log.LogInformation("LocalLotteryReady Sources={Sources} Unavailable={Unavailable} ClientUI=NOT_OBSERVED",lotteries,commerce.LotteryUnavailable.Count);
            Phase("ItemPricesAndLottery");
            if(equipmentCraft is not null)
            {
                int craftEquipment=equipmentCraft.Prepare(items.PreparedTemplateIds.Concat(existingIds)
                    .Concat(LocalEquipmentCraftCatalog.TicketTemplateIds));
                itemCount=items.Prepare(equipmentCraft.TemplateIds);
                log.LogInformation("LocalEquipmentCraftReady Equipment={Equipment} Policy=Native100Standard Upgrade=80 Forge=430 EnchantBead=272 ClientUI=NOT_OBSERVED",craftEquipment);
            }
            Phase("EquipmentCraft");
            // Gift, lottery and crafting acquisition can add items after the
            // merchant/old-inventory pass. Freeze sale values for those items too.
            foreach(uint id in items.PreparedTemplateIds)commerce.PreheatItem(id);
            OptionalRun("QualityBoxes",()=>commerce.PrepareQualityBoxes(items.PreparedTemplateIds.Concat(existingIds),items,oculusEquipment));
            if(localStore is SqliteStateStore weaponStore)
            {weaponStore.BindWeaponTemplates(items);weaponStore.BindBattlePassDefinition(commerce.BattlePass);
                if(dungeons is LocalDungeonCatalog fields)weaponStore.BindAeterna(()=>fields.Expedition.Rules);
                if(resources is PvfResourceProvider activityPvf)
                {
                    weaponStore.BindActivityCatalog(new LocalActivityCatalog(activityPvf,equipmentCraft));
                    weaponStore.BindMileageAchievements(LocalMileageCatalog.Achievements(activityPvf));
                }
            }
            int carryCount=Optional("MailCarryPolicy",()=>mailPolicy?.Prepare(items.PreparedTemplateIds.Concat(existingIds))??0,0);
            if(mailPolicy is {Mismatched.Count:>0})log.LogWarning("LocalMailAttachmentMismatch Items={Items}",string.Join(',',mailPolicy.Mismatched.Order().Take(50)));
            log.LogInformation("LocalMailCarryPolicyReady Templates={Templates} PlayerMail=CrossAccount BagCapacity=Persisted ClientUI=NOT_OBSERVED",carryCount);
            cancellationToken.ThrowIfCancellationRequested();
            var itemReport=Path.Combine(root,"runtime","logs","pvf-items.json");
            Directory.CreateDirectory(Path.GetDirectoryName(itemReport)!);
            File.WriteAllText(itemReport,System.Text.Json.JsonSerializer.Serialize(new
            {
                commerce.TownCount,commerce.AreaCount,commerce.MerchantCount,commerce.ShopCount,
                Products=commerce.NpcPurchaseTemplates.Length,Items=items.PreparedTemplateIds.Count(),
                GiftBoxes=giftBoxes,Lotteries=lotteries,commerce.SceneGaps,commerce.MerchantGaps,commerce.ProductGaps,commerce.RecoveredShopTemplates,
                commerce.GiftBoxUnavailableReasons,commerce.LotteryUnavailable,commerce.GoldPotUnavailable
            },new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
            log.LogInformation("LocalPvfItemRegistryReady Products={Products} ProductGaps={Gaps} Report={Path}",
                commerce.NpcPurchaseTemplates.Length,commerce.ProductGaps.Length,itemReport);
            Phase("QualityAndMail");
            foreach(var townResource in towns!.ResourceProbes)
                log.LogInformation("LocalTownResourceReady {Path} {Bytes} {Sha256}",townResource.Path,townResource.Bytes,townResource.Sha256);
            log.LogInformation("LocalEntryReady Account=local Templates={Count} Tutorial=LocalDirectTown OtherGameplay=PENDING ClientUI=NOT_OBSERVED",count);
            foreach(var gap in towns.CatalogGaps)
                log.LogWarning("LocalTownRoutingGap Town={Town} Area={Area} Path={Path} Reason={Reason}",gap.Town,gap.Area,gap.Path,gap.Reason);
            log.LogInformation("LocalTownRoutesReady Towns={Towns} DeclaredAreas={Declared} PreparedAreas={Count} RouteDeclarations={Routes} Gaps={Gaps} SeriaWarp=QualifiedXuiMenu CollisionGeometry=PENDING",
                towns.TownCount,towns.DeclaredAreaCount,townCount,towns.DeclaredRouteCount,towns.CatalogGaps.Length);
            log.LogInformation("LocalDungeonCatalogReady PreparedDefinitions={Count} Scope=OrdinaryRooms CombatSource={Source} ClientUI=NOT_OBSERVED",dungeonCount,dungeonExperience is null?"Disabled":"ClientDelegated");
            log.LogInformation("LocalGameplayCatalogReady Skills={Skills} Quests={Quests} Commerce={Commerce} Items={Items} ClientUI=NOT_OBSERVED",skillCount,questCount,commerceCount,itemCount);
            if(commerce is not null)
            {
                log.LogInformation("LocalTownCommerceReady Towns={Towns} Areas={Areas} Merchants={Merchants} Shops={Shops} SharedShopPlacements={SharedShopPlacements}",commerce.TownCount,commerce.AreaCount,commerce.MerchantCount,commerce.ShopCount,commerce.SharedShopPlacementCount);
                foreach(var gap in commerce.SceneGaps)log.LogWarning("LocalCommerceSceneGap Town={Town} Area={Area} Path={Path} Reason={Reason}",gap.Town,gap.Area,gap.Path,gap.Reason);
                foreach(var gap in commerce.MerchantGaps)log.LogWarning("LocalCommerceMerchantGap Npc={Npc} Shop={Shop} Path={Path} Reason={Reason}",gap.Npc,gap.Shop,gap.Path,gap.Reason);
            }
            log.LogInformation("LocalFateReady Layouts={Layouts} Enabled={Enabled} ClientUI=NOT_OBSERVED",fateLayouts,fate?.Definition is not null);
            log.LogInformation("LocalFateExchangeReady Enabled={Enabled} Products={Products} ClientUI=NOT_OBSERVED",fateExchangeCount!=0,fateExchange?.Definition?.Offers.Count??0);
            log.LogInformation("LocalFateRewardBoxesReady Enabled={Enabled} Products={Products} ClientUI=NOT_OBSERVED",fateRewardBoxCount!=0,fateRewardBoxes?.Definition?.Boxes.Count??0);
        }
        Phase("CatalogDiagnostics");
        if(resources is PvfResourceProvider preparedResources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            preparedResources.FlushPreparationCache();
            var cache=preparedResources.PreparationCacheInfo;
            log.LogInformation("PvfPreparationCache Entries={Entries} Bytes={Bytes} Hits={Hits} Misses={Misses} Skipped={Skipped}",cache.Entries,cache.Bytes,cache.Hits,cache.Misses,preparedResources.PreparationCacheSkipped);
            preparedResources.ReleasePreparationCache();
        }
        Phase("CacheFlush");
        // Catalog preparation allocates tens of gigabytes of short-lived text and leaves a large,
        // fragmented heap behind. Compact once before players arrive and return the unused pages.
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode=System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,blocking:true,compacting:true);
        var heap=GC.GetGCMemoryInfo();
        log.LogInformation("StartupHeapCompacted LiveBytes={LiveBytes} CommittedBytes={CommittedBytes} FragmentedBytes={FragmentedBytes}",
            heap.HeapSizeBytes,heap.TotalCommittedBytes,heap.FragmentedBytes);
        Phase("HeapCompaction");
        await server.StartAsync(cancellationToken);
        await ClientLaunchPreparation.WriteReadyAsync(root,server,localStore!=null,cancellationToken,runtimeLog?.RunId,runtimeLog?.EventsPath,localGmCommands);
        Phase("ListenAndReady");
        _watch=WatchAsync();log.LogInformation("FoundationReady LocalEntry={LocalEntry} OtherGameplay=PENDING ClientUI=NOT_OBSERVED",localStore!=null);
    }
    private async Task WatchAsync()
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try { while(await timer.WaitForNextTickAsync(_watchStop.Token)) if(File.Exists(stopFile)) {lifetime.StopApplication();return;} }
        catch(OperationCanceledException) when(_watchStop.IsCancellationRequested) { }
    }
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _watchStop.Cancel();await _watch;await server.StopAsync();
        File.Delete(ClientLaunchPreparation.ReadyPath(root));_watchStop.Dispose();
        if(localStore is SqliteStateStore sqlite)await sqlite.CheckpointPlayersAsync(cancellationToken);
    }
}
