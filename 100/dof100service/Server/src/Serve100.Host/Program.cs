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
    public static async Task<int> Main(string[] args)
    {
        RuntimeLogging? runtimeLog=null;
        BoundedConsoleTextWriter? boundedOut=null,boundedError=null;
        var originalOut=Console.Out;var originalError=Console.Error;
        UnhandledExceptionEventHandler? fatalHandler=null;
        EventHandler<UnobservedTaskExceptionEventArgs>? unobservedHandler=null;
        try
        {
            if(args.Contains("--create-release-database",StringComparer.Ordinal))return await ReleaseDatabaseCommand.RunAsync(args);
            if(args.Contains("--gm-cera",StringComparer.Ordinal))return await LocalGmOperatorService.RunClientAsync(args);
            if(args.Contains("--gm-wallet",StringComparer.Ordinal))return await LocalGmOperatorService.RunWalletClientAsync(args);
            string root=Directory.GetCurrentDirectory();bool requestStop=false,prepareClient=false,checkInputs=false,boundedConsole=false;string? evidenceRoot=null,runId=null;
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
                else throw new ArgumentException("Supported arguments: [--root <directory>] [--request-stop | --prepare-client | --check-inputs [--evidence-root <readonly directory>]]");
            }
            if((requestStop?1:0)+(prepareClient?1:0)+(checkInputs?1:0)>1 || evidenceRoot!=null && !checkInputs)
                throw new ArgumentException("Stop, client preparation and input precheck are separate operations; --evidence-root is for --check-inputs only");
            if(runId!=null && (requestStop || prepareClient || checkInputs))throw new ArgumentException("--run-id is for a server run only");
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
            var testModules=builder.Configuration.GetSection("TestModules").Get<TestModuleOptions>() ?? new();testModules.Validate(options);
            var gameplay=builder.Configuration.GetSection("Gameplay").Get<LocalEntryOptions>() ?? new();gameplay.Validate(testModules.CounterEnabled,options);
            if(gameplay.LocalAccountEnabled)
            {
                options.ConfigureLocalGameChannels();
                string? clientDirectory=string.IsNullOrWhiteSpace(gameplay.ClientDirectory)?null:Path.GetFullPath(gameplay.ClientDirectory,root);
                string identityMode=(builder.Configuration["Resources:PvfIdentityMode"]??"fast").Trim().ToLowerInvariant();
                if(identityMode is not ("fast" or "strict"))
                    throw new InvalidDataException("Resources:PvfIdentityMode must be 'fast' or 'strict'");
                string preparationMode=(builder.Configuration["Resources:PvfPreparationMode"]??"lazy").Trim().ToLowerInvariant();
                if(preparationMode is not ("lazy" or "full"))
                    throw new InvalidDataException("Resources:PvfPreparationMode must be 'lazy' or 'full'");
                var pvfIdentity=identityMode=="strict"
                    ?await PvfStartupIntegrity.CheckAsync(effective.PvfPath,clientDirectory,builder.Configuration["Resources:PvfSha256"])
                    :await PvfStartupIntegrity.CheckFastAsync(effective.PvfPath,clientDirectory,builder.Configuration["Resources:PvfSha256"]);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Kind="PvfStartupIdentity",Mode=identityMode,Identity=pvfIdentity}));
                builder.Services.AddSingleton(new LocalPreparationOptions(preparationMode));
                builder.Services.AddSingleton(sp=>
                {
                    var lazy=new Lazy<LocalResourcePreparation>(()=>new LocalResourcePreparation(
                        sp.GetRequiredService<LocalPreparationOptions>(),
                        sp.GetRequiredService<ILocalEntryStore>(),
                        sp.GetRequiredService<LocalCharacterTemplates>(),
                        sp.GetRequiredService<LocalTownRoutes>(),
                        sp.GetRequiredService<LocalQuestCatalog>(),
                        sp.GetRequiredService<LocalArcadeCatalog>(),
                        sp.GetRequiredService<LocalOculusCatalog>(),
                        sp.GetRequiredService<LocalOculusRewardCatalog>(),
                        sp.GetService<LocalWisdomEquipmentCatalog>(),
                        sp.GetRequiredService<ILocalDungeonCatalog>(),
                        sp.GetRequiredService<LocalFateCatalog>(),
                        sp.GetRequiredService<LocalFateExchangeCatalog>(),
                        sp.GetRequiredService<LocalFateRewardBoxCatalog>(),
                        sp.GetService<LocalDungeonExperienceCatalog>(),
                        sp.GetService<LocalDungeonDropCatalog>(),
                        sp.GetService<LocalAwakeningMaterialDropCatalog>(),
                        sp.GetService<LocalOculusBossEquipmentCatalog>(),
                        sp.GetService<LocalDungeonCardRewardCatalog>(),
                        sp.GetService<LocalDungeonPaidCardRewardCatalog>(),
                        sp.GetService<LocalGhentPremiumCardRewardCatalog>(),
                        sp.GetRequiredService<LocalSkillCatalog>(),
                        sp.GetRequiredService<LocalProgressionCatalog>(),
                        sp.GetRequiredService<LocalCommerceCatalog>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>(),
                        sp.GetRequiredService<LocalPvfCharacterRenameCatalog>(),
                        sp.GetRequiredService<LocalDisguiseCatalog>(),
                        sp.GetRequiredService<LocalPvfContainerCouponCatalog>(),
                        sp.GetRequiredService<LocalPvfCargoStageGiftCatalog>(),
                        sp.GetRequiredService<LocalCashAvatarCatalog>(),
                        sp.GetRequiredService<LocalPvfRandomBoxCatalog>(),
                        sp.GetRequiredService<LocalPvfAncientHeroLuckyBoxCatalog>(),
                        sp.GetRequiredService<LocalEquipmentCraftCatalog>(),
                        sp.GetRequiredService<LocalPlayerMailPolicy>(),
                        sp.GetService<LocalGhentSpecialRewardCatalog>(),
                        sp.GetRequiredService<ILogger<LocalResourcePreparation>>()));
                    var gate=new LocalPreparationGate();
                    gate.Configure(token=>lazy.Value.PrepareCoreAsync(token),token=>lazy.Value.PrepareAsync(token));
                    return gate;
                });
            }
            string database=effective.OwnedRuntimePath("Storage:Database"),diagnostics=effective.OwnedRuntimePath("Diagnostics:Frames"),stop=effective.OwnedRuntimePath("Lifecycle:StopFile");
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
            builder.Services.AddSingleton(sp=>new SqliteStateStore(database,gameplay.LocalAccountEnabled
                ?sp.GetRequiredService<LocalPlayerMailPolicy>():null));
            builder.Services.AddSingleton<IStateStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
            if(gameplay.LocalAccountEnabled)
            {
                builder.Services.AddSingleton(new LocalGmPolicy(gameplay.GmAccounts));
                builder.Services.AddSingleton(sp=>new LocalGmOperatorService(root,sp.GetRequiredService<LocalGmPolicy>(),sp.GetRequiredService<ILogger<LocalGmOperatorService>>()));
                builder.Services.AddSingleton<ILocalEntryStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
                builder.Services.AddSingleton<ILocalAssetsStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
                builder.Services.AddSingleton<ILocalPlayerMailStore>(sp=>sp.GetRequiredService<SqliteStateStore>());
            }
            if(testDatabase!=null)
            {
                var testStore=new SqliteStateStore(testDatabase);builder.Services.AddSingleton<ICounterStore>(testStore);
                if(testModules.SharedBoundaryEnabled)builder.Services.AddSingleton<IAdjustmentStore>(testStore);
            }
            // Durable indexes live under this server's owned runtime.  PVF
            // itself remains read-only; replacing it invalidates entries by
            // directory/source fingerprints and falls back to a fresh parse.
            string pvfIndexCache=Path.Combine(root,"runtime","pvf-index-cache");
            builder.Services.AddSingleton(_=>new PvfResourceProvider(pvf,effective.ClientProfilePath,pvfIndexCache));
            builder.Services.AddSingleton<LocalAvatarCompoundCatalog>();
            builder.Services.AddSingleton<LocalAbsoluteAvatarCatalog>();
            builder.Services.AddSingleton<LocalUniqueAvatarCatalog>();
            builder.Services.AddSingleton<LocalAvatarDrillCatalog>();
            builder.Services.AddSingleton<LocalEmblemSocketCatalog>();
            builder.Services.AddSingleton<LocalAvatarConversionCatalog>();
            builder.Services.AddSingleton<LocalAvatarDisassemblyCatalog>();
            builder.Services.AddSingleton<LocalAuraSkinCatalog>();
            builder.Services.AddSingleton<LocalPetNameCatalog>();
            builder.Services.AddSingleton<IResourceProvider>(sp=>sp.GetRequiredService<PvfResourceProvider>());
            builder.Services.AddSingleton(sp=>new LocalGmApcCatalog(sp.GetRequiredService<PvfResourceProvider>()));
            if(gameplay.LocalAccountEnabled)
            {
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
                builder.Services.AddSingleton(sp=>new LocalCommerceCatalog(sp.GetRequiredService<PvfResourceProvider>()) {BattlePassSchedule=gameplay.BattlePassSchedule()});
                builder.Services.AddSingleton(sp=>new LocalDisguiseCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalUniqueAvatarActionCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalAvatarCloneCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalCommerceCatalog>(sp=>sp.GetRequiredService<LocalCommerceCatalog>());
                builder.Services.AddSingleton(sp=>new LocalPvfContainerCouponCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalPvfCargoStageGiftCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalEquipmentCraftCatalog(sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<LocalCommerceCatalog>()));
                builder.Services.AddSingleton<ILocalEquipmentCraftCatalog>(sp=>sp.GetRequiredService<LocalEquipmentCraftCatalog>());
                builder.Services.AddSingleton(sp=>new LocalPvfAncientHeroLuckyBoxCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalPvfRandomBoxCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton(sp=>new LocalCashAvatarCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalCashAvatarCatalog>(sp=>sp.GetRequiredService<LocalCashAvatarCatalog>());
                builder.Services.AddSingleton(sp=>new LocalPvfItemTemplates(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalItemTemplates>(sp=>sp.GetRequiredService<LocalPvfItemTemplates>());
                builder.Services.AddSingleton<LocalInventorySortCatalog>();
                builder.Services.AddSingleton(sp=>new LocalPlayerMailPolicy(sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<ILocalItemTemplates>()));
                builder.Services.AddSingleton<ILocalPlayerMailPolicy>(sp=>sp.GetRequiredService<LocalPlayerMailPolicy>());
                builder.Services.AddSingleton<ILocalCharacterTemplates>(sp=>new LocalGameplayCharacterTemplates(sp.GetRequiredService<LocalCharacterTemplates>(),sp.GetRequiredService<ILocalSkillCatalog>(),sp.GetRequiredService<ILocalProgressionCatalog>()));
                builder.Services.AddSingleton(sp=>new LocalTownRoutes(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalTeleportCatalog>(sp=>sp.GetRequiredService<LocalPvfItemTemplates>().Teleports);
                builder.Services.AddSingleton(sp=>new LocalFateCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalFateCatalog>(sp=>sp.GetRequiredService<LocalFateCatalog>());
                builder.Services.AddSingleton(sp=>new LocalFateExchangeCatalog(sp.GetRequiredService<PvfResourceProvider>(),null));
                builder.Services.AddSingleton<ILocalFateExchangeCatalog>(sp=>sp.GetRequiredService<LocalFateExchangeCatalog>());
                builder.Services.AddSingleton(sp=>new LocalFateRewardBoxCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalFateRewardBoxCatalog>(sp=>sp.GetRequiredService<LocalFateRewardBoxCatalog>());
                builder.Services.AddSingleton<ILocalTownRoutes>(sp=>new LocalFateTownRoutes(sp.GetRequiredService<LocalTownRoutes>(),sp.GetRequiredService<ILocalFateCatalog>()));
                builder.Services.AddSingleton<ILocalDungeonCatalog>(sp=>new LocalDungeonCatalog(sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<ILocalQuestCatalog>(),
                    gameplay.ClientDelegatedCombatEnabled?sp.GetRequiredService<ILocalWisdomEquipmentCatalog>():null));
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
                        sp.GetRequiredService<LocalPvfItemTemplates>(),sp.GetRequiredService<LocalOculusBossEquipmentCatalog>()));
                    builder.Services.AddSingleton<ILocalWisdomEquipmentCatalog>(sp=>sp.GetRequiredService<LocalWisdomEquipmentCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalDungeonCardRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>()));
                    builder.Services.AddSingleton<ILocalDungeonCardRewardCatalog>(sp=>sp.GetRequiredService<LocalDungeonCardRewardCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalDungeonPaidCardRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>()));
                    builder.Services.AddSingleton(sp=>new LocalGhentPremiumCardRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),
                        sp.GetRequiredService<LocalPvfItemTemplates>(),sp.GetRequiredService<LocalDungeonPaidCardRewardCatalog>(),challengeOnly:true));
                    builder.Services.AddSingleton<ILocalDungeonPaidCardRewardCatalog>(sp=>sp.GetRequiredService<LocalGhentPremiumCardRewardCatalog>());
                    builder.Services.AddSingleton(sp=>new LocalGhentSpecialRewardCatalog(sp.GetRequiredService<PvfResourceProvider>(),sp.GetRequiredService<LocalPvfItemTemplates>()));
                    builder.Services.AddSingleton<ILocalDungeonSpecialRewardCatalog>(sp=>sp.GetRequiredService<LocalGhentSpecialRewardCatalog>());
                }
                var channels=LocalChannelCatalog.Read(Path.GetFullPath(gameplay.ChannelScript,root),includeOculus:true);
                builder.Services.AddSingleton(sp=>new LocalEntryModule(sp.GetRequiredService<ILocalEntryStore>(),channels.ChannelScript,
                    ()=>sp.GetRequiredService<TcpServer>().GamePort,channels,id=>sp.GetRequiredService<TcpServer>().GameChannelPort(id)));
                builder.Services.AddSingleton(sp=>new LocalDeathLifecycle(sp.GetRequiredService<LocalEntryModule>(),sp.GetRequiredService<ILocalOculusCatalog>(),
                    dropSource:gameplay.ClientDelegatedCombatEnabled?sp.GetRequiredService<ILocalDungeonDropCatalog>():null));
            }
            builder.Services.AddSingleton(_=>new JsonLinesDiagnosticSink(diagnostics,ownedRoot:root));
            builder.Services.AddSingleton<IDiagnosticSink>(sp=>sp.GetRequiredService<JsonLinesDiagnosticSink>());
            builder.Services.AddSingleton(sp=>new TcpServer(options,gameplay.LocalAccountEnabled
                    ? null
                    : RouteRegistry.Foundation(CounterModule.Routes(testModules.CounterEnabled).Concat(AdjustmentModule.Routes(testModules.SharedBoundaryEnabled)),preserveEntryEvidence:true),
                sp.GetRequiredService<IDiagnosticSink>(),sp.GetRequiredService<ILogger<TcpServer>>(),gameplay.LocalAccountEnabled
                    ? null
                    : testModules.CounterEnabled
                    ? ()=>new GameSession(options.SessionQueueCapacity,testModules.SharedBoundaryEnabled
                        ? new AdjustmentExecutor(sp.GetRequiredService<ICounterStore>(),sp.GetRequiredService<IAdjustmentStore>())
                        : new CounterExecutor(sp.GetRequiredService<ICounterStore>())) : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalDeathLifecycle>() : null,runId:runtimeLog!.RunId,
                nativePartyNotices:gameplay.LocalAccountEnabled&&gameplay.NativePartyNotices,nativeChannelInformation:gameplay.LocalAccountEnabled,
                petNames:gameplay.LocalAccountEnabled?sp.GetRequiredService<LocalPetNameCatalog>():null,
                nativeTownProfile140:gameplay.NativeTownProfile140,
                routeFactory:gameplay.LocalAccountEnabled ? ()=>
                {
                    var preparation=sp.GetRequiredService<LocalPreparationGate>();
                    return RouteRegistry.Foundation(LocalPreparationModule.Routes(
                        GameplayRoutes(sp,gameplay.ClientDelegatedCombatEnabled),preparation),preserveEntryEvidence:false);
                } : null,
                transportSessionFactory:gameplay.LocalAccountEnabled ? kind =>
                {
                    var operatorService=sp.GetRequiredService<LocalGmOperatorService>();
                    if(kind==TransportKind.Channel)
                        return operatorService.Register(new GameSession(options.SessionQueueCapacity,
                            new ChannelEntryExecutor(new FoundationExecutor())));
                    var preparation=sp.GetRequiredService<LocalPreparationGate>();
                    // Only the small account/roster index is needed to create
                    // a game session.  The full executor graph is built after
                    // character selection, once drops, shops and mail have
                    // finished their own on-demand preparation.
                    preparation.EnsureCoreAsync().GetAwaiter().GetResult();
                    var core=new LocalEntryExecutor(sp.GetRequiredService<ILocalEntryStore>(),
                        sp.GetRequiredService<ILocalCharacterTemplates>(),sp.GetRequiredService<ILocalTownRoutes>(),
                        sp.GetRequiredService<ILocalQuestCatalog>(),sp.GetRequiredService<ILocalOculusCatalog>());
                    var deferred=new DeferredGameplayExecutor(core,preparation,
                        ()=>GameplayExecutor(sp,gameplay.ClientDelegatedCombatEnabled));
                    return operatorService.Register(new GameSession(options.SessionQueueCapacity,deferred));
                } : null));
            builder.Services.AddSingleton<IHostedService>(sp=>new FoundationService(sp.GetRequiredService<TcpServer>(),sp.GetRequiredService<IStateStore>(),
                sp.GetRequiredService<IResourceProvider>(),sp.GetRequiredService<IHostApplicationLifetime>(),sp.GetRequiredService<ILogger<FoundationService>>(),probe,stop,
                testModules.CounterEnabled ? sp.GetRequiredService<ICounterStore>() : null,
                testModules.SharedBoundaryEnabled ? sp.GetRequiredService<IAdjustmentStore>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<ILocalEntryStore>() : null,
                root,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalPreparationGate>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalPreparationOptions>() : null,
                runtimeLog,
                localGmCommands:gameplay.LocalAccountEnabled && sp.GetRequiredService<LocalGmPolicy>().CanUse(LocalAccountSnapshot.LocalAccount),
                pvfProvider:sp.GetRequiredService<PvfResourceProvider>()));
            if(gameplay.LocalAccountEnabled)builder.Services.AddSingleton<IHostedService>(sp=>sp.GetRequiredService<LocalGmOperatorService>());
            var host=builder.Build();Exception? primaryFailure=null;
            try
            {
                var log=host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Serve100.Runtime");
                log.LogInformation("ServerRunStarting {RunId} {EventsPath} {HostPath}",runtimeLog!.RunId,runtimeLog.EventsPath,typeof(Program).Assembly.Location);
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
    private static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> GameplayRoutes(IServiceProvider services,bool delegatedCombat)
    {
        var quests=services.GetRequiredService<ILocalQuestCatalog>();
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes=LocalSkillsModule.Routes(new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync)
            .Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes(services.GetRequiredService<LocalEntryModule>().Routes(),services.GetRequiredService<LocalInventorySortCatalog>().Prepare),services.GetRequiredService<LocalAvatarCloneCatalog>().Prepare)),quests)
            .Concat(LocalCommerceModule.Routes()).Concat(LocalLotteryModule.Routes()).Concat(LocalEquipmentCraftModule.Routes()).Concat(LocalPotionModule.Routes()).Concat(LocalTeleportModule.Routes()).Concat(LocalPlayerMailModule.Routes()).Concat(LocalFateExchangeModule.Routes())
            .Select(LocalClassChangeModule.WithReplacementState).Concat(new LocalClassChangeModule(quests).Routes())
            .Select(LocalGoldExpansionModule.WithState).Concat(LocalGoldExpansionModule.Routes());
        routes=new LocalQuestQuestionModule(quests).Routes(routes);
        routes=LocalCommunicatorModule.Routes(routes);
        routes=LocalArcadeModule.Routes(routes);
        routes=LocalOculusModule.Routes(routes,services.GetRequiredService<ILocalOculusCatalog>());
        routes=new LocalQuestTicketModule(quests).Routes(routes);
        routes=new LocalLevel100CapsuleModule(quests).Routes(routes);
        routes=LocalFatigueItemModule.Routes(routes);
        routes=LocalAvatarDyeModule.Routes(routes);
        routes=routes.Concat(LocalContainerCouponModule.Routes());
        routes=LocalQualityBoxModule.Routes(routes);
        routes=LocalAvatarAbilityChangeModule.Routes(routes,ids=>services.GetRequiredService<LocalCommerceCatalog>().AvatarAbilityChanges.Prepare(ids));
        routes=LocalEquipmentDurabilityModule.Routes(routes);
        routes=routes.Concat(LocalAuraSkinModule.Routes(services.GetRequiredService<LocalAuraSkinCatalog>().Prepare,services.GetRequiredService<LocalAuraSkinCatalog>().PreparePet));
        routes=LocalAvatarConversionModule.Routes(routes,services.GetRequiredService<LocalAvatarConversionCatalog>().Prepare);
        routes=routes.Concat(LocalAvatarCompoundModule.Routes(services.GetRequiredService<LocalAvatarCompoundCatalog>().Prepare,services.GetRequiredService<LocalAvatarCompoundCatalog>().PrepareMemory));
        routes=routes.Concat(LocalAbsoluteAvatarModule.Routes(services.GetRequiredService<LocalAbsoluteAvatarCatalog>().Prepare));
        routes=routes.Concat(LocalAvatarDisassemblyModule.Routes(services.GetRequiredService<LocalAvatarDisassemblyCatalog>().Prepare));
        routes=routes.Concat(LocalAvatarDrillModule.Routes(services.GetRequiredService<LocalAvatarDrillCatalog>().Prepare));
        routes=routes.Concat(LocalEmblemModule.Routes());
        routes=routes.Select(x=>LocalUniqueAvatarModule.WithGauge(x,services.GetRequiredService<ILocalAssetsStore>())).Concat(LocalUniqueAvatarModule.Routes(services.GetRequiredService<LocalUniqueAvatarCatalog>().Prepare));
        routes=LocalPetHatchModule.Routes(routes);
        routes=LocalCharacterRenameModule.Routes(routes);
        routes=LocalPetRenameModule.Routes(routes);
        routes=LocalDisguiseModule.Routes(routes);
        routes=new LocalExperienceItemModule(services.GetRequiredService<LocalPvfItemTemplates>(),quests).Routes(routes);
        routes=routes.Concat(new LocalLevelTicketModule(quests).Routes());
        if(delegatedCombat)routes=LocalRubyTreasureModule.Routes(LocalTournamentModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonDropsModule.Routes(LocalDungeonCombatModule.Routes(routes,quests)))));
        if(delegatedCombat)routes=LocalDungeonSpecialRewardsModule.Routes(routes);
        if(delegatedCombat)routes=LocalAbaddonModule.Routes(routes);
        routes=LocalRevivalModule.Routes(routes,quests,services.GetRequiredService<ILocalOculusCatalog>()).Concat(new LocalGmModule(services.GetRequiredService<LocalGmPolicy>(),
            quests,services.GetRequiredService<LocalPvfItemTemplates>(),services.GetRequiredService<LocalPlayerMailPolicy>(),
            services.GetRequiredService<LocalCommerceCatalog>(),services.GetRequiredService<LocalCashAvatarCatalog>(),services.GetRequiredService<LocalGmApcCatalog>(),
            services.GetRequiredService<LocalEquipmentCraftCatalog>()).Routes());
        routes=routes.Concat(LocalRandomBoxModule.Routes());
        routes=LocalAncientHeroLuckyBoxModule.Routes(routes);
        routes=LocalBattlePassModule.Routes(LocalPremiumModule.Routes(routes),()=>services.GetRequiredService<LocalCommerceCatalog>().BattlePass);
        routes=LocalAutomaticRepairModule.Routes(routes);
        routes=LocalCharacterServiceModule.Routes(LocalHpMpModule.Routes(routes.Concat(LocalSevenBuffModule.Routes())));
        routes=LocalCrystalContractModule.Routes(routes);
        routes=LocalBuffRegistrationModule.Routes(routes);
        routes=LocalAuraSkinModule.PetUseRoutes(routes,services.GetRequiredService<LocalAuraSkinCatalog>().PreparePet);
        routes=routes.Concat(LocalUniqueAvatarActionModule.Routes(services.GetRequiredService<LocalUniqueAvatarActionCatalog>().Prepare));
        return LocalInventoryAcquisitionModule.Routes(LocalPetCareModule.Routes(LocalCommerceModule.WithCatalog(LocalFateBoxModule.Routes(LocalFateModule.Routes(routes,services.GetRequiredService<ILocalFateCatalog>(),services.GetRequiredService<LocalCommerceCatalog>().BattlePassSchedule),
            services.GetRequiredService<ILocalFateCatalog>(),services.GetRequiredService<ILocalFateRewardBoxCatalog>()),services.GetRequiredService<ILocalCommerceCatalog>()),services.GetRequiredService<LocalCommerceCatalog>().PetCare));
    }
    private static ICommandExecutor GameplayExecutor(IServiceProvider services,bool delegatedCombat)
    {
        var assets=services.GetRequiredService<ILocalAssetsStore>();
        ICommandExecutor executor=new LocalEntryExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalCharacterTemplates>(),services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalOculusCatalog>());
        var quests=services.GetRequiredService<ILocalQuestCatalog>();
        var progression=services.GetRequiredService<ILocalProgressionCatalog>();
        var luck=delegatedCombat?services.GetRequiredService<ILocalDungeonDropCatalog>().LuckPolicy:null;
        executor=new LocalDungeonExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalDungeonCatalog>(),executor,assets,quests,delegatedCombat,luck);
        if(luck is not null)executor=new LocalDungeonLuckExecutor(assets,luck,executor);
        if(delegatedCombat)
        {
            executor=new LocalDungeonCombatExecutor(assets,quests,progression,services.GetRequiredService<ILocalDungeonExperienceCatalog>(),
                executor,true,services.GetRequiredService<ILocalDungeonDropCatalog>(),services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalItemTemplates>().Get,
                materialDrops:services.GetRequiredService<ILocalAwakeningMaterialDropCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),
                oculusEquipment:services.GetRequiredService<ILocalOculusBossEquipmentCatalog>(),legacyOculusRewards:true,
                enableServerQuestDropRolls:true,nativeDropOnly:false,
                objectDrops:services.GetRequiredService<ILocalDungeonObjectDropCatalog>());
            executor=new LocalDungeonPickupExecutor(assets,executor);
        }
        executor=new LocalAssetsExecutor(assets,executor,services.GetRequiredService<ILocalItemTemplates>(),services.GetRequiredService<LocalInventorySortCatalog>());
        executor=new LocalLotteryExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>(),executor,towns:services.GetRequiredService<ILocalTownRoutes>());
        executor=new LocalQualityBoxExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().QualityBoxes,executor);
        executor=new LocalAvatarAbilityChangeExecutor(assets,new LocalAvatarAbilityChangeSkillCatalog(
            services.GetRequiredService<LocalCommerceCatalog>().AvatarAbilityChanges,services.GetRequiredService<ILocalSkillCatalog>()),executor);
        executor=new LocalEquipmentDurabilityExecutor(assets,executor);
        executor=new LocalSpecialAssetsExecutor(assets,executor,services.GetRequiredService<LocalAvatarCloneCatalog>());
        executor=new LocalSkillsExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalProgressionCatalog>(),executor,quests:quests,delegatedCombat:delegatedCombat);
        executor=new LocalDuelTrainingSkillsExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),quests,executor,delegatedCombat);
        executor=new LocalClassChangeExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),progression,executor);
        executor=new LocalClassTicketExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().FindClassTicket,
            services.GetRequiredService<ILocalSkillCatalog>(),progression,quests,services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalQuestsExecutor(assets,services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalProgressionCatalog>(),services.GetRequiredService<ILocalItemTemplates>().Get,executor,services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalSkillCatalog>(),delegatedCombat);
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
            services.GetRequiredService<ILocalCashAvatarCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),skills:services.GetRequiredService<ILocalSkillCatalog>());
        executor=new LocalCharacterRenameExecutor(assets,services.GetRequiredService<ILocalEntryStore>(),
            (ILocalCharacterRenameStore)assets,services.GetRequiredService<LocalPvfCharacterRenameCatalog>(),executor,
            services.GetRequiredService<ILocalTownRoutes>());
        executor=new LocalEquipmentCraftExecutor(assets,services.GetRequiredService<ILocalEquipmentCraftCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalCargoStageGiftExecutor(assets,services.GetRequiredService<LocalPvfCargoStageGiftCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalContainerCouponExecutor(assets,services.GetRequiredService<LocalPvfContainerCouponCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalAvatarDyeExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().AvatarDyes,executor);
        executor=new LocalAuraSkinExecutor(assets,services.GetRequiredService<LocalAuraSkinCatalog>(),executor);
        executor=new LocalAvatarConversionExecutor(assets,services.GetRequiredService<LocalAvatarConversionCatalog>(),executor);
        executor=new LocalAvatarCompoundExecutor(assets,services.GetRequiredService<LocalAvatarCompoundCatalog>(),executor);
        executor=new LocalAbsoluteAvatarExecutor(assets,services.GetRequiredService<LocalAbsoluteAvatarCatalog>(),executor);
        executor=new LocalAvatarDisassemblyExecutor(assets,services.GetRequiredService<LocalAvatarDisassemblyCatalog>(),executor);
        executor=new LocalAvatarDrillExecutor(assets,services.GetRequiredService<LocalAvatarDrillCatalog>(),executor);
        executor=new LocalEmblemExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        executor=new LocalEquipmentEmblemExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        executor=new LocalEquipmentSocketExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        executor=new LocalUniqueAvatarExecutor(assets,services.GetRequiredService<LocalUniqueAvatarCatalog>(),executor);
        executor=new LocalPetHatchExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetHatches,executor);
        executor=new LocalPetRenameExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetRenames,executor);
        executor=new LocalRandomBoxExecutor(assets,services.GetRequiredService<LocalPvfRandomBoxCatalog>(),executor);
        executor=new LocalAncientHeroLuckyBoxExecutor(assets,services.GetRequiredService<LocalPvfAncientHeroLuckyBoxCatalog>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalAutomaticRepairExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>(),executor);
        executor=new LocalSevenBuffExecutor(assets,executor);
        executor=new LocalCrystalContractExecutor(assets,executor);
        executor=new LocalBuffRegistrationExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),executor);
        executor=new LocalBattlePassExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().BattlePass,services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalHpMpRecoveryExecutor(assets,executor);
        executor=new LocalPotionExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),executor,clientDelegatedCombatEnabled:delegatedCombat);
        executor=new LocalPetCareExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetCare,executor);
        executor=new LocalDisguiseExecutor(assets,services.GetRequiredService<LocalDisguiseCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalUniqueAvatarActionExecutor(assets,services.GetRequiredService<LocalUniqueAvatarActionCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalFatigueItemExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalExperienceItemExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),progression,
            services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalLevelTicketExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),(ILocalQuestTicketCatalog)quests,
            progression,services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalPlayerMailExecutor(services.GetRequiredService<ILocalPlayerMailStore>(),services.GetRequiredService<ILocalPlayerMailPolicy>(),executor);
        executor=new LocalRevivalExecutor(assets,executor);
        if(delegatedCombat)executor=new LocalDungeonSettlementExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,executor,
            cardRewards:services.GetRequiredService<ILocalDungeonCardRewardCatalog>(),
            paidCardRewards:services.GetRequiredService<ILocalDungeonPaidCardRewardCatalog>(),
            services.GetRequiredService<ILocalDungeonSpecialRewardCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),
            oculusRewards:services.GetRequiredService<ILocalOculusRewardCatalog>(),
            completionRewards:services.GetRequiredService<ILocalDungeonCompletionRewardCatalog>(),luck:luck);
        if(delegatedCombat)executor=new LocalTournamentExitExecutor(assets,new LocalTournamentExecutor(assets,services.GetRequiredService<ILocalItemTemplates>(),executor));
        if(delegatedCombat)executor=new LocalDungeonSpecialRewardCountExecutor(assets,services.GetRequiredService<ILocalDungeonSpecialRewardCatalog>(),executor,
            oculusRewards:services.GetRequiredService<ILocalOculusRewardCatalog>());
        if(delegatedCombat)executor=new LocalRubyTreasureExecutor(assets,services.GetRequiredService<ILocalDungeonCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalGmExecutor(assets,quests,services.GetRequiredService<LocalPvfItemTemplates>().GetGm,
            services.GetRequiredService<LocalGmPolicy>(),executor,services.GetRequiredService<LocalCommerceCatalog>().FindGmSpecialItem,
            services.GetRequiredService<LocalGmApcCatalog>().Get,delegatedCombat);
        executor=new LocalFateExecutor(assets,services.GetRequiredService<ILocalFateCatalog>(),executor);
        executor=new LocalFateBoxExecutor(assets,services.GetRequiredService<ILocalFateCatalog>(),executor,
            services.GetRequiredService<ILocalFateRewardBoxCatalog>());
        executor=new LocalFateExchangeExecutor(assets,services.GetRequiredService<ILocalFateExchangeCatalog>(),executor);
        executor=new LocalArcadeExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalArcadeCatalog>(),executor,delegatedCombat,services.GetRequiredService<ILocalQuestCatalog>());
        executor=new LocalOculusExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalOculusCatalog>(),executor,delegatedCombat,assetsStore:assets);
        if(delegatedCombat)executor=new LocalAbaddonMechanicsExecutor(assets,executor);
        return new ChannelEntryExecutor(new LocalMailboxPresentationExecutor(executor));
    }
}
internal sealed class FoundationService(TcpServer server,IStateStore store,IResourceProvider resources,
    IHostApplicationLifetime lifetime,ILogger log,string probe,string stopFile,ICounterStore? counterStore,IAdjustmentStore? adjustmentStore,
    ILocalEntryStore? localStore,string root,
    LocalPreparationGate? preparation=null,LocalPreparationOptions? preparationOptions=null,
    RuntimeLogging? runtimeLog=null,bool localGmCommands=false,PvfResourceProvider? pvfProvider=null) : IHostedService
{
    private readonly CancellationTokenSource _watchStop=new();
    private Task _watch=Task.CompletedTask;
    private Task _corePreparation=Task.CompletedTask;
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await store.InitializeAsync(cancellationToken);
        if(counterStore!=null)
        {await counterStore.InitializeCounterAsync(cancellationToken);log.LogInformation("TestCounterReady Mode=TEST_ONLY FormalGameplay=PENDING");}
        if(adjustmentStore!=null)
        {await adjustmentStore.InitializeAdjustmentAsync(cancellationToken);log.LogInformation("TestSharedBoundaryReady Mode=TEST_ONLY FormalGameplay=PENDING");}
        ResourceProbe result=resources.Probe(probe);log.LogInformation("ResourceReady {Format} {Count} {Path} {Bytes} {Sha256}",result.Format,result.FileCount,result.Path,result.Bytes,result.Sha256);
        if(localStore!=null)
        {
            await localStore.InitializeLocalEntryAsync(cancellationToken);
            if((preparationOptions?.Mode??"lazy")=="full")
                await preparation!.EnsureAsync(cancellationToken);
            else
                log.LogInformation("LocalResourcePreparationDeferred Mode=lazy Trigger=first-gameplay-request");
        }
        await server.StartAsync(cancellationToken);
        if(localStore!=null&&preparation is not null&&(preparationOptions?.Mode??"lazy")!="full")
        {
            // Start the small account/roster index as soon as listeners are
            // ready, without delaying server readiness.  The first client
            // connection still joins this shared task, so the PVF work is
            // overlapped with the external client/resource startup instead of
            // being paid after the game socket connects.
            _corePreparation=PrepareCoreInBackgroundAsync(preparation);
        }
        await ClientLaunchPreparation.WriteReadyAsync(root,server,localStore!=null,cancellationToken,runtimeLog?.RunId,runtimeLog?.EventsPath,localGmCommands);
        _watch=WatchAsync();log.LogInformation("FoundationReady LocalEntry={LocalEntry} OtherGameplay=PENDING ClientUI=NOT_OBSERVED",localStore!=null);
    }
    private async Task PrepareCoreInBackgroundAsync(LocalPreparationGate gate)
    {
        try
        {
            await gate.EnsureCoreAsync().ConfigureAwait(false);
            log.LogInformation("LocalResourceCorePreparationBackgroundFinished Trigger=server-ready");
        }
        catch(Exception error)
        {
            log.LogError(error,"LocalResourceCorePreparationBackgroundFailed Action=StopForSafety");
            lifetime.StopApplication();
        }
    }
    private async Task WatchAsync()
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while(await timer.WaitForNextTickAsync(_watchStop.Token))
            {
                if(File.Exists(stopFile)) {lifetime.StopApplication();return;}
                if(pvfProvider is null) continue;
                try
                {
                    if(pvfProvider.ReloadIfChanged())
                    {
                        log.LogWarning("PvfResourceVersionChanged Path={Path} Generation={Generation} Action=StopForSnapshotRebuild",pvfProvider.CurrentVersion?.FullPath,pvfProvider.CurrentVersion?.Generation);
                        lifetime.StopApplication();
                        return;
                    }
                }
                catch(Exception error)
                {
                    log.LogError(error,"PvfResourceVersionCheckFailed Action=StopForSafety");
                    lifetime.StopApplication();
                    return;
                }
            }
        }
        catch(OperationCanceledException) when(_watchStop.IsCancellationRequested) { }
    }
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _watchStop.Cancel();
        await _watch.ConfigureAwait(false);
        await server.StopAsync().ConfigureAwait(false);
        try
        {
            // Do not release the provider while a heavy catalog is still
            // reading PVF.  The gate owns the cancellation token and waits
            // for both core and heavy tasks, including failed tasks.
            if(preparation is not null)
                await preparation.StopAsync(CancellationToken.None).ConfigureAwait(false);
            else
                await _corePreparation.ConfigureAwait(false);
        }
        catch(Exception error)
        {
            log.LogError(error,"LocalResourcePreparationStopFailed Action=ContinueHostShutdown");
        }
        finally
        {
            try { File.Delete(ClientLaunchPreparation.ReadyPath(root)); }
            finally { _watchStop.Dispose(); }
        }
    }
}
