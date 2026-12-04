using System.Text.Json;
using Dnf100.Multiplayer;

if(args.Length==1&&args[0]=="--party-disconnect-self-test"){
    await PartyDisconnectTests.Run();return;
}
if(args.Length==1&&args[0]=="--raid-wire-self-test"){
    RaidClient100WireTests.Run();return;
}
if(args.Length==1&&args[0]=="--trade-self-test"){
    NativeTradeInventoryPlanTests.Run();NativeTradeOfferBookTests.Run();
    await NativeGoldTradeStoreTests.Run();await TownTradeTests.Run();await NativeAssetHandoffTests.Run();await TownMirrorTests.Run();await TownPartyTests.Run();return;
}
if(args.Length==1&&args[0]=="--shared-dungeon-self-test"){
    SharedDungeonCatalogTests.Run();await SharedMovementRecoveryTests.Run();await SharedSelectorRecoveryTests.Run();await SharedDungeonWorldTests.Run();await SharedDungeonSessionTests.Run();await SharedAdmissionRecoveryTests.Run();await SharedDungeonNavigationTests.Run();await SharedDungeonNavigationTests.Run(true);return;
}
if(args.Length>0&&args[0]=="--prepare-raid-combat"){AuthenticatedRaidCombatRuntime.Prepare(args);return;}
if(args is ["--list-multiplayer-channel-ports"]){
    Console.WriteLine(JsonSerializer.Serialize(OrdinaryChannelGroup.Routes(),JsonSerializerOptions.Web));
    return;
}
if(args is ["--observe-group",var groupDirectory]){
    using var stop=new CancellationTokenSource();
    Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;stop.Cancel();};
    try{await OrdinaryChannelGroup.Run(groupDirectory,stop.Token);}catch(OperationCanceledException){}
    return;
}
if(args.Length==2&&args[0] is "--observe" or "--observe-until-stop"){
    var config=JsonSerializer.Deserialize<ShadowConfig>(File.ReadAllText(args[1]),new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new InvalidDataException("Missing observation configuration");
    using var stop=new CancellationTokenSource();Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;stop.Cancel();};
    if(args[0]=="--observe-until-stop")_=Task.Run(async()=>{await Console.In.ReadLineAsync();await stop.CancelAsync();});
    if(config.AuthenticatedRaidCombat is not null){await AuthenticatedRaidCombatRuntime.Run(config,stop.Token);return;}
    if(config.NativePilot is not null){await NativePilotRuntime.Run(config,stop.Token);return;}
    if(config.AuthenticatedChannel11 is not null){await AuthenticatedChannel11Runtime.Run(config,stop.Token);return;}
    using var gateway=new ShadowGateway(config,args[1]);await gateway.Run(stop.Token);return;
}

Console.WriteLine("Use --observe-group or --observe with your channel configuration.");
