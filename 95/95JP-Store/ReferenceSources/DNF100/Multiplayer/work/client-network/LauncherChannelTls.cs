using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Dnf100.ClientNetwork;

public static class LauncherChannelTls
{
    public const int SecretLength=32;
    public static SslApplicationProtocol Protocol {get;}=new("dnf100-launcher/1");
    public static SslApplicationProtocol RelayRegistrationProtocol {get;}=new("dnf100-launcher/2");

    public static bool ValidateCertificate(X509Certificate? presented,SslPolicyErrors errors,ReadOnlySpan<byte> hash)
    {
        // The launcher ships a pinned self-signed certificate. The only
        // tolerated validation error is the missing public trust chain.
        if(presented is null||(errors&~SslPolicyErrors.RemoteCertificateChainErrors)!=0)return false;
        using var certificate=new X509Certificate2(presented);
        var now=DateTime.UtcNow;
        return certificate.NotBefore.ToUniversalTime()<=now&&now<certificate.NotAfter.ToUniversalTime()&&
            CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256),hash);
    }

    public static async Task Connect(SslStream stream,string host,byte[] certificateHash,byte[] secret,CancellationToken token,bool registerRelay=false)
    {
        if(certificateHash.Length!=32||secret.Length!=SecretLength)throw new ArgumentException("Invalid launcher channel credential");
        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{
            TargetHost=host,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
            ApplicationProtocols=registerRelay?[RelayRegistrationProtocol,Protocol]:[Protocol],
            RemoteCertificateValidationCallback=(_,certificate,_,errors)=>ValidateCertificate(certificate,errors,certificateHash)
        },token);
        if(stream.NegotiatedApplicationProtocol!=Protocol&&(!registerRelay||stream.NegotiatedApplicationProtocol!=RelayRegistrationProtocol))
            throw new AuthenticationException("Wrong launcher channel protocol");
        await stream.WriteAsync(secret,token);
    }
}
