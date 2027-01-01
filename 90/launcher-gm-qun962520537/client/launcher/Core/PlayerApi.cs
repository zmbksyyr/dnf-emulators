using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace ServerS5A3;

public sealed record HttpTraceSample(string HttpTraceId, string EndpointKind, int HttpStatus, double DurationMs, string ObservedUtc, long MonoTicks, string? ServerDateUtc = null);

public sealed record LoginReply(bool Ok, string? Account_id, string? Token, string? Message)
{
    [System.Text.Json.Serialization.JsonPropertyName("assist_token")]
    public string? AssistToken { get; init; }
    public DiagnosticGrant? Diagnostics { get; init; }
    public string? Code { get; init; }
    public long RetryAfter { get; init; }
    public string? BindingCode { get; init; }
    public string? BoundQQ { get; init; }
    public long ExpiresAt { get; init; }
    public string[] Groups { get; init; } = [];
}
public sealed class AccountApiException(LoginReply reply) : InvalidOperationException(reply.Message ?? "账号服务暂不可用。")
{
    public string? Code => reply.Code;
    public long RetryAfter => reply.RetryAfter;
}

public sealed class PlayerApi : IDisposable
{
    private static readonly Lazy<string> Notice = new(ClientParts.K7P4.Text);
    public static string OpenSourceNotice => Notice.Value;
    public HttpClient Http { get; }
    public PlayerProfile Profile { get; }
    private readonly Action<int>? responseObserved;
    private readonly Action<HttpTraceSample>? traceObserved;
    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, TypeInfoResolver = CoreJson.Default };
    public PlayerApi(PlayerProfile profile, Action<int>? responseObserved = null, Action<HttpTraceSample>? traceObserved = null)
    {
        Profile = profile;
        this.responseObserved = responseObserved;
        this.traceObserved = traceObserved;
        Http = new HttpClient(new HttpClientHandler {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            ServerCertificateCustomValidationCallback = (request, cert, chain, errors) =>
                CertificateAllowed(request.RequestUri!, cert, errors, profile)
        }) { BaseAddress = new Uri(profile.ApiUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(20) };
    }
    public static bool CertificateAllowed(Uri uri, X509Certificate2? cert, SslPolicyErrors errors, PlayerProfile profile)
    {
        if (cert == null || uri.Scheme != "https") return false;
        var origin = new Uri(profile.ApiUrl);
        if (uri.Host != origin.Host || uri.Port != origin.Port) return errors == SslPolicyErrors.None;
        return DateTime.UtcNow >= cert.NotBefore.ToUniversalTime() && DateTime.UtcNow <= cert.NotAfter.ToUniversalTime()
            && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0
            && Convert.ToHexString(SHA256.HashData(cert.RawData)).Equals(profile.CertificateSha256, StringComparison.OrdinalIgnoreCase);
    }
    public async Task<LoginReply> Submit(string action, string account, string password, string device, string? newPassword = null, string? diagnosticCorrelationId = null, ClientParts.V2N8? release = null)
    {
        if (action is not ("register" or "login" or "binding-code" or "password")) throw new ArgumentException(nameof(action));
        var traceId = "http-" + Guid.NewGuid().ToString("N")[..16];
        var watch = Stopwatch.StartNew();
        using var request = new HttpRequestMessage(HttpMethod.Post, Profile.ApiUrl + "/api/account/" + action) {
            Content = JsonContent.Create(new AccountRequest(account, password, device) { newPassword = newPassword, requireQQBinding = Profile.RequireQQBinding, diagnosticCorrelationId = diagnosticCorrelationId }, CoreJson.Default.AccountRequest)
        };
        request.Headers.TryAddWithoutValidation("X-PurpleMagic-Trace", traceId);
        if (action == "login") await ClientParts.Q6R3.Bind(Http, request, release ?? throw new InvalidDataException("未校验发行文件。"), CancellationToken.None);
        using var response = await Http.SendAsync(request);
        var elapsed = watch.Elapsed.TotalMilliseconds;
        var serverDate = response.Headers.Date?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        try { responseObserved?.Invoke((int)response.StatusCode); } catch (Exception) { }
        try { traceObserved?.Invoke(new(traceId, "account_" + action, (int)response.StatusCode, Math.Round(elapsed, 3), DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), Stopwatch.GetTimestamp(), serverDate)); } catch (Exception) { }
        var status = (int)response.StatusCode;
        if (status is 502 or 503 or 504)
            throw new AccountApiException(new(false, null, null,
                $"已连接玩家网关，账号服务暂不可用（HTTP {status}）。请稍后再试。"));
        LoginReply? reply;
        try
        {
            reply = await response.Content.ReadFromJsonAsync(CoreJson.Default.LoginReply);
        }
        catch (JsonException)
        {
            // 网关也可能返回纯文本或空响应，不能把原始响应当作账号消息显示。
            throw new AccountApiException(new(false, null, null,
                $"账号服务返回的数据格式异常（HTTP {status}）。请联系管理员。"));
        }
        if (!response.IsSuccessStatusCode || reply?.Ok != true) throw new AccountApiException(reply ?? new(false, null, null, "账号服务暂不可用。"));
        if (action == "login" && Profile.RequireQQBinding && string.IsNullOrWhiteSpace(reply.BoundQQ))
            throw new InvalidOperationException("服务器未返回 QQ 绑定验证结果，请联系管理员更新账号服务。");
        return reply;
    }
    public async Task CheckStatus()
    {
        using var response = await Http.GetAsync(Profile.ApiUrl + "/api/status");
        response.EnsureSuccessStatusCode();
    }
    public void Dispose() => Http.Dispose();
}
