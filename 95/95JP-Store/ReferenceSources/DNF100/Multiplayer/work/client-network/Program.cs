using Dnf100.ClientNetwork;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

if(args.Length==1&&args[0]=="--self-test"){await NetworkTests.Run();await NetworkTests.NegotiatedRelayRegistration();await TcpForwarderTests.Run();return;}
if(args.Length==2&&args[0]=="--public-udp-probe"){await NetworkTests.PublicProbe(args[1]);return;}
if(args is ["--forward" or "--forward-local22"]){
    try{await Forward(args[0]=="--forward-local22");}
    catch(System.Net.Sockets.SocketException e)when(e.SocketErrorCode==System.Net.Sockets.SocketError.AddressAlreadyInUse){Console.Error.WriteLine("本机游戏端口被占用，请先正常退出其他游戏或原版本地服务。");Environment.ExitCode=1;}
    catch(Exception e){Console.Error.WriteLine("游戏网络组件未能启动，请查看 logs 中的网络日志。失败类型："+e.GetType().Name);Environment.ExitCode=1;}
    return;
}
throw new ArgumentException("Expected --forward, --self-test or --public-udp-probe output");

static async Task Forward(bool local){
    string? line=await Console.In.ReadLineAsync();if(line is null||line.Length>256)throw new InvalidDataException("Missing client network startup");using var request=JsonDocument.Parse(line);if(!request.RootElement.GetProperty("start").GetBoolean())throw new InvalidDataException("Invalid client network startup");
    bool expansion22=request.RootElement.TryGetProperty("expansion22",out var expansion)&&expansion.GetBoolean();
    int[] ports=LauncherForwardingRoutes.TcpPorts(expansion22);
    bool hasChannel=request.RootElement.TryGetProperty("gameChannelPort",out var channel);
    int channelPort=hasChannel?channel.GetInt32():LauncherForwardingRoutes.Channel11Port;
    bool authenticatedRaidRecruitment=request.RootElement.TryGetProperty("authenticatedRaidRecruitment",out var recruitment)&&recruitment.GetBoolean();
    if(authenticatedRaidRecruitment&&channelPort!=AuthenticatedChannel11Network.TcpPort)
        throw new InvalidDataException("Raid recruitment requires the authenticated ordinary channel");
    byte[]? secret=null;
    TcpGameForwarder.LauncherCredential? credential=null;
    if(hasChannel)
    {
        if(!LauncherForwardingRoutes.SupportsAuthenticatedChannel(channelPort))throw new InvalidDataException("Unrecognized authenticated game channel");
        var token=request.RootElement.GetProperty("sessionToken").GetString();
        if(token?.Length!=LauncherChannelTls.SecretLength*2)throw new InvalidDataException("Invalid launcher session token");
        secret=Convert.FromHexString(token);
        var certHash=Convert.FromHexString("01b796e073c8e68197e13e1d8b7e195e183ad601bd234c83db260197f417e9ec");
        if(local){
            using var cert=System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"server.crt")));
            certHash=cert.GetCertHash(HashAlgorithmName.SHA256);
        }
        credential=new(certHash,secret);
    }
    object outputGate=new();void Log(object value){lock(outputGate)Console.WriteLine(JsonSerializer.Serialize(value));}
    try{
        var server=local?IPAddress.Loopback:IPAddress.Parse("82.157.201.19");
        await using var udp=new UdpLoopbackBridge(server,allowedRemotePorts:LauncherForwardingRoutes.UdpPorts(channelPort,authenticatedRaidRecruitment));
        var routes=ports.Select(port=>{
            var route=LauncherForwardingRoutes.TcpRoute(server,port,channelPort,credential,authenticatedRaidRecruitment);
            if(!local)return route;
            var target=route.Credential is not null?server:IPAddress.Parse(port==7001?"127.0.0.4":"127.0.0.2");
            return route with{LocalAddress=IPAddress.Parse("127.0.0.3"),ServerAddress=target,NativeChannel=route.Credential is not null};
        });
        await using var tcp=new TcpGameForwarder(udp,routes,Log);
        tcp.Start();Log(new{ready=true,tcpRoutes=tcp.Endpoints.Count,udpLoopbackTranslation=true,authenticatedChannel=credential is not null,gameChannelPort=channelPort,authenticatedRaidRecruitment,expansion22});await Console.In.ReadToEndAsync();await tcp.DisposeAsync();Log(new{stopped=true,statistics=udp.Statistics});
    }finally{if(secret is not null)CryptographicOperations.ZeroMemory(secret);}
}
