using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            string root=Directory.GetCurrentDirectory();bool requestStop=false,prepareClient=false,checkInputs=false;string? evidenceRoot=null;
            for(int i=0;i<args.Length;i++)
            {
                // BAT supplies its own default root; a later explicit root keeps the existing override contract.
                if(args[i]=="--root" && i+1<args.Length)root=Path.GetFullPath(args[++i]);
                else if(args[i]=="--request-stop" && !requestStop)requestStop=true;
                else if(args[i]=="--prepare-client" && !prepareClient)prepareClient=true;
                else if(args[i]=="--check-inputs" && !checkInputs)checkInputs=true;
                else if(args[i]=="--evidence-root" && evidenceRoot==null && i+1<args.Length)evidenceRoot=args[++i];
                else throw new ArgumentException("Supported arguments: [--root <directory>] [--request-stop | --prepare-client | --check-inputs [--evidence-root <readonly directory>]]");
            }
            if((requestStop?1:0)+(prepareClient?1:0)+(checkInputs?1:0)>1 || evidenceRoot!=null && !checkInputs)
                throw new ArgumentException("Stop, client preparation and input precheck are separate operations; --evidence-root is for --check-inputs only");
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
            string database=effective.OwnedRuntimePath("Storage:Database"),diagnostics=effective.OwnedRuntimePath("Diagnostics:Frames"),stop=effective.OwnedRuntimePath("Lifecycle:StopFile");
            string? testDatabase=testModules.CounterEnabled ? effective.OwnedRuntimePath("Storage:TestDatabase") : null;
            if(testDatabase!=null && (!testDatabase.StartsWith(Path.Combine(root,"runtime","test-modules")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                || string.Equals(testDatabase,database,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Test counter database must be separate and under Next/runtime/test-modules");
            string pvf=effective.PvfPath,probe=effective.PvfProbe;
            if(File.Exists(stop)) File.Delete(stop); // Owned stop request only; never touches the original service.
            builder.Services.Configure<HostOptions>(o=>o.ShutdownTimeout=TimeSpan.FromSeconds(15));
            var stateStore=new SqliteStateStore(database);
            builder.Services.AddSingleton<IStateStore>(stateStore);
            if(gameplay.LocalAccountEnabled)builder.Services.AddSingleton<ILocalEntryStore>(stateStore);
            if(testDatabase!=null)
            {
                var testStore=new SqliteStateStore(testDatabase);builder.Services.AddSingleton<ICounterStore>(testStore);
                if(testModules.SharedBoundaryEnabled)builder.Services.AddSingleton<IAdjustmentStore>(testStore);
            }
            builder.Services.AddSingleton(_=>new PvfResourceProvider(pvf,effective.ClientProfilePath));
            builder.Services.AddSingleton<IResourceProvider>(sp=>sp.GetRequiredService<PvfResourceProvider>());
            if(gameplay.LocalAccountEnabled)
            {
                builder.Services.AddSingleton(sp=>new LocalCharacterTemplates(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalCharacterTemplates>(sp=>sp.GetRequiredService<LocalCharacterTemplates>());
                builder.Services.AddSingleton(sp=>new LocalTownRoutes(sp.GetRequiredService<PvfResourceProvider>()));
                builder.Services.AddSingleton<ILocalTownRoutes>(sp=>sp.GetRequiredService<LocalTownRoutes>());
                builder.Services.AddSingleton<ILocalDungeonCatalog>(sp=>new LocalDungeonCatalog(sp.GetRequiredService<PvfResourceProvider>()));
                byte[] script=LocalEntryModule.ReadChannelScript(Path.GetFullPath(gameplay.ChannelScript,root));
                builder.Services.AddSingleton(sp=>new LocalEntryModule(sp.GetRequiredService<ILocalEntryStore>(),script,()=>sp.GetRequiredService<TcpServer>().GamePort));
            }
            builder.Services.AddSingleton(_=>new JsonLinesDiagnosticSink(diagnostics));
            builder.Services.AddSingleton<IDiagnosticSink>(sp=>sp.GetRequiredService<JsonLinesDiagnosticSink>());
            builder.Services.AddSingleton(sp=>new TcpServer(options,RouteRegistry.Foundation(gameplay.LocalAccountEnabled
                    ? sp.GetRequiredService<LocalEntryModule>().Routes()
                    : CounterModule.Routes(testModules.CounterEnabled).Concat(AdjustmentModule.Routes(testModules.SharedBoundaryEnabled)),preserveEntryEvidence:!gameplay.LocalAccountEnabled),
                sp.GetRequiredService<IDiagnosticSink>(),sp.GetRequiredService<ILogger<TcpServer>>(),gameplay.LocalAccountEnabled
                    ? ()=>new GameSession(options.SessionQueueCapacity,new ChannelEntryExecutor(new LocalDungeonExecutor(
                        sp.GetRequiredService<ILocalEntryStore>(),sp.GetRequiredService<ILocalTownRoutes>(),sp.GetRequiredService<ILocalDungeonCatalog>(),
                        new LocalEntryExecutor(sp.GetRequiredService<ILocalEntryStore>(),sp.GetRequiredService<ILocalCharacterTemplates>(),sp.GetRequiredService<ILocalTownRoutes>()))))
                    : testModules.CounterEnabled
                    ? ()=>new GameSession(options.SessionQueueCapacity,testModules.SharedBoundaryEnabled
                        ? new AdjustmentExecutor(sp.GetRequiredService<ICounterStore>(),sp.GetRequiredService<IAdjustmentStore>())
                        : new CounterExecutor(sp.GetRequiredService<ICounterStore>())) : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalEntryModule>() : null));
            builder.Services.AddSingleton<IHostedService>(sp=>new FoundationService(sp.GetRequiredService<TcpServer>(),sp.GetRequiredService<IStateStore>(),
                sp.GetRequiredService<IResourceProvider>(),sp.GetRequiredService<IHostApplicationLifetime>(),sp.GetRequiredService<ILogger<FoundationService>>(),probe,stop,
                testModules.CounterEnabled ? sp.GetRequiredService<ICounterStore>() : null,
                testModules.SharedBoundaryEnabled ? sp.GetRequiredService<IAdjustmentStore>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<ILocalEntryStore>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalCharacterTemplates>() : null,root,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<LocalTownRoutes>() : null,
                gameplay.LocalAccountEnabled ? sp.GetRequiredService<ILocalDungeonCatalog>() : null));
            using var host=builder.Build();await host.RunAsync();return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Outcome="StartupOrShutdownFailed",Error=ex.ToString()}));return 1; }
    }
}
internal sealed class FoundationService(TcpServer server,IStateStore store,IResourceProvider resources,
    IHostApplicationLifetime lifetime,ILogger log,string probe,string stopFile,ICounterStore? counterStore,IAdjustmentStore? adjustmentStore,
    ILocalEntryStore? localStore,LocalCharacterTemplates? templates,string root,LocalTownRoutes? towns=null,
    ILocalDungeonCatalog? dungeons=null) : IHostedService
{
    private readonly CancellationTokenSource _watchStop=new();
    private Task _watch=Task.CompletedTask;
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
            int count=templates!.Prepare();
            int townCount=towns!.Prepare();
            int dungeonCount=dungeons!.Available(2,byte.MaxValue).Length;
            cancellationToken.ThrowIfCancellationRequested();
            foreach(var townResource in towns.ResourceProbes)
                log.LogInformation("LocalTownResourceReady {Path} {Bytes} {Sha256}",townResource.Path,townResource.Bytes,townResource.Sha256);
            await localStore.InitializeLocalEntryAsync(cancellationToken);
            log.LogInformation("LocalEntryReady Account=local Templates={Count} Tutorial=LocalDirectTown OtherGameplay=PENDING ClientUI=NOT_OBSERVED",count);
            log.LogInformation("LocalTownRoutesReady Areas={Count} SupportedAreas=38/0:38/1:38/2 CollisionGeometry=PENDING",townCount);
            log.LogInformation("LocalDungeonCatalogReady Gate=2 OrdinaryDefinitions={Count} Scope=InitialRoom ClientUI=NOT_OBSERVED",dungeonCount);
        }
        await server.StartAsync(cancellationToken);
        await ClientLaunchPreparation.WriteReadyAsync(root,server,localStore!=null,cancellationToken);
        _watch=WatchAsync();log.LogInformation("FoundationReady LocalEntry={LocalEntry} OtherGameplay=PENDING ClientUI=NOT_OBSERVED",localStore!=null);
    }
    private async Task WatchAsync()
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try { while(await timer.WaitForNextTickAsync(_watchStop.Token)) if(File.Exists(stopFile)) {lifetime.StopApplication();return;} }
        catch(OperationCanceledException) when(_watchStop.IsCancellationRequested) { }
    }
    public async Task StopAsync(CancellationToken cancellationToken)
    { _watchStop.Cancel();await _watch;await server.StopAsync();File.Delete(ClientLaunchPreparation.ReadyPath(root));_watchStop.Dispose(); }
}
