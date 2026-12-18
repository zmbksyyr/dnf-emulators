using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Dnf100.Multiplayer;

internal sealed record LauncherGameAuthConfig(string CertificatePath,string PrivateKeyPath,string SessionUrl);
internal sealed record LauncherSession(uint Mid,DateTimeOffset ExpiresAt,int GameChannelPort=0,bool AuthenticatedRaidRecruitment=false);

internal sealed class LauncherGameAuthentication(
    X509Certificate2 certificate,Func<byte[],CancellationToken,Task<LauncherSession?>> lookup,int? expectedPort=null,
    bool requireRaidRecruitment=false) : IDisposable
{
    private HttpClient? client;

    internal static LauncherGameAuthentication Open(LauncherGameAuthConfig configuration,int? expectedPort=null,bool requireRaidRecruitment=false)
    {
        var uri=new Uri(configuration.SessionUrl,UriKind.Absolute);
        if(uri.Scheme!=Uri.UriSchemeHttps||!IPAddress.TryParse(uri.Host,out var ip)||!IPAddress.IsLoopback(ip)||
            uri.AbsolutePath!="/launcher/v1/session"||uri.Query.Length!=0||uri.Fragment.Length!=0||uri.UserInfo.Length!=0)
            throw new ArgumentException("A local HTTPS launcher session endpoint is required");

        using var pem=X509Certificate2.CreateFromPemFile(configuration.CertificatePath,configuration.PrivateKeyPath);
        var serialized=pem.Export(X509ContentType.Pfx);
        X509Certificate2 certificate;
        try{certificate=X509CertificateLoader.LoadPkcs12(serialized,null);}
        finally{CryptographicOperations.ZeroMemory(serialized);}
        var hash=certificate.GetCertHash(HashAlgorithmName.SHA256);
        var http=new HttpClient(new HttpClientHandler{
            AllowAutoRedirect=false,UseProxy=false,
            ServerCertificateCustomValidationCallback=(_,remote,_,errors)=>
                Dnf100.ClientNetwork.LauncherChannelTls.ValidateCertificate(remote,errors,hash)
        });
        return new(certificate,Lookup,expectedPort,requireRaidRecruitment){client=http};

        async Task<LauncherSession?> Lookup(byte[] secret,CancellationToken token)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",Convert.ToHexStringLower(secret));
            using var response=await http.SendAsync(request,token);
            if(response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests||(int)response.StatusCode>=500)
                throw new HttpRequestException("Launcher session service unavailable",null,response.StatusCode);
            return response.StatusCode==HttpStatusCode.OK
                ?await response.Content.ReadFromJsonAsync<LauncherSession>(cancellationToken:token)
                :null;
        }
    }

    internal async Task<LauncherLoginBinding> Accept(SslStream stream,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{
            ServerCertificate=certificate,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
            ApplicationProtocols=[Dnf100.ClientNetwork.LauncherChannelTls.RelayRegistrationProtocol,Dnf100.ClientNetwork.LauncherChannelTls.Protocol]
        },deadline.Token);
        if(stream.NegotiatedApplicationProtocol!=Dnf100.ClientNetwork.LauncherChannelTls.Protocol&&
           stream.NegotiatedApplicationProtocol!=Dnf100.ClientNetwork.LauncherChannelTls.RelayRegistrationProtocol)
            throw new AuthenticationException("Wrong launcher channel protocol");
        var secret=new byte[Dnf100.ClientNetwork.LauncherChannelTls.SecretLength];
        try{
            await stream.ReadExactlyAsync(secret,deadline.Token);
            var session=await lookup(secret,deadline.Token);
            if(session is null||session.Mid==0||session.ExpiresAt<=DateTimeOffset.UtcNow||
               expectedPort is {} route&&session.GameChannelPort!=route||
               requireRaidRecruitment&&!session.AuthenticatedRaidRecruitment)
                throw new AuthenticationException("Launcher session unavailable or expired");
            return new(session.Mid,secret.ToArray(),lookup,expectedPort,requireRaidRecruitment);
        }finally{CryptographicOperations.ZeroMemory(secret);}
    }

    public void Dispose(){client?.Dispose();certificate.Dispose();}
}

// Each connection can acquire only the native identity authenticated by its launcher.
internal sealed class LauncherLoginBinding(uint mid,byte[] credential,Func<byte[],CancellationToken,Task<LauncherSession?>> lookup,
    int? expectedPort=null,bool requireRaidRecruitment=false) : IDisposable
{
    private readonly byte[] identity=Encoding.ASCII.GetBytes(mid.ToString(CultureInfo.InvariantCulture));
    private readonly object credentialLock=new();
    private byte[]? secret=credential;
    private int loginSent,established;
    internal uint Mid=>mid;
    internal bool Established=>Volatile.Read(ref established)!=0;

    internal async Task<bool> CheckCurrent(CancellationToken token)
    {
        if(!Established)return false;
        byte[] snapshot;
        lock(credentialLock)
        {
            if(secret is null)return false;
            snapshot=secret.ToArray();
        }
        try
        {
            for(int attempt=1;attempt<=3;attempt++)
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var session=await lookup(snapshot,deadline.Token);
                    lock(credentialLock)
                        return secret is not null&&session?.Mid==mid&&session.ExpiresAt>DateTimeOffset.UtcNow&&
                            (expectedPort is null||session.GameChannelPort==expectedPort)&&
                            (!requireRaidRecruitment||session.AuthenticatedRaidRecruitment);
                }
                catch(Exception error)when(!token.IsCancellationRequested&&error is OperationCanceledException or HttpRequestException or IOException)
                {
                    if(attempt<3)await Task.Delay(100*attempt,token);
                }
            }
            return false;
        }
        catch(System.Text.Json.JsonException){return false;}
        finally{CryptographicOperations.ZeroMemory(snapshot);}
    }

    internal void CheckClientHeader(byte kind,ushort opcode,uint size)
    {
        if(kind!=1||(!Established&&(opcode is not (1 or 1554)||size is <13 or >4096)))
            throw new AuthenticationException("Command arrived before game login completed");
    }

    internal void CheckClientIdentity(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(Established||body.Length<4+identity.Length||
            BinaryPrimitives.ReadUInt32LittleEndian(body)!=(uint)identity.Length||
            !body.Slice(4,identity.Length).SequenceEqual(identity))
            throw new AuthenticationException("Native login does not belong to the launcher session");
        if(opcode==1)
        {
            if(Interlocked.Exchange(ref loginSent,1)!=0)
                throw new AuthenticationException("Native login already submitted");
        }
        else if(Volatile.Read(ref loginSent)!=0)
            throw new AuthenticationException("Native prelogin arrived after login");
    }

    internal void CheckNativeLogin(ReadOnlySpan<byte> body)
    {
        if(body.IsEmpty||body[0]!=1)return;
        if(Volatile.Read(ref loginSent)==0||body.Length<13||BinaryPrimitives.ReadUInt32LittleEndian(body[5..])!=mid)
            throw new AuthenticationException("Native login returned a different account");
        Volatile.Write(ref established,1);
    }

    public void Dispose()
    {
        lock(credentialLock)
        {
            if(secret is null)return;
            CryptographicOperations.ZeroMemory(secret);
            secret=null;
        }
    }
}
