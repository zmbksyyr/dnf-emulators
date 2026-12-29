using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
namespace NativeLauncher;
public sealed record Credentials(string Account,string Password);
public sealed record LoginReply(bool Ok,string? Message,string? Token,string? Account,int ChannelPort,string? AdvertiseAddress,bool Registered);
public sealed record Session(string Account,string Token,int ChannelPort,string Host);
public sealed class AccountClient:IDisposable
{
 readonly HttpClient http; public Uri Endpoint {get;}
 public AccountClient(string endpoint)
 {
  if(!Uri.TryCreate(endpoint,UriKind.Absolute,out var uri)||uri.Scheme!="http"||!IPAddress.TryParse(uri.Host,out var ip)||(!IPAddress.IsLoopback(ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)||uri.UserInfo!=""||uri.AbsolutePath!="/"||uri.Query!=""||uri.Fragment!="") throw new ArgumentException("仅允许本机 HTTP 地址（例如 http://127.0.0.1:7000/）");
  Endpoint=uri;http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false}){BaseAddress=uri,Timeout=TimeSpan.FromSeconds(12)};
 }
 public static void Validate(Credentials c)
 {
  if(c.Account.Length<3||c.Account.Length>32||!c.Account.All(x=>char.IsLetterOrDigit(x)||x is '_' or '-' or '.'))throw new ArgumentException("账号为 3..32 位字母数字或 _ - .");
  if(c.Password.Length<4||c.Password.Length>64)throw new ArgumentException("密码长度为 4..64；空格不会被自动删改");
 }
 async Task<JsonDocument> Send(string path,object? body,CancellationToken ct)
 {
  using var response=body is null?await http.GetAsync(path,ct):await http.PostAsJsonAsync(path,body,ct);
  if(!response.IsSuccessStatusCode)throw new InvalidOperationException(response.StatusCode switch {HttpStatusCode.Unauthorized=>"密码错误或会话失效",HttpStatusCode.Forbidden=>"账号已停用或请求被拒绝",HttpStatusCode.NotFound=>"账号或接口不存在",HttpStatusCode.Conflict=>"账号已存在",HttpStatusCode.BadRequest=>"账号或请求格式无效",_=>"服务请求失败 HTTP "+(int)response.StatusCode});
  if(response.Content.Headers.ContentLength>65536)throw new InvalidOperationException("服务响应超限");
  using var stream=await response.Content.ReadAsStreamAsync(ct); using var memory=new MemoryStream(); var buffer=new byte[4096]; int n;
  while((n=await stream.ReadAsync(buffer,ct))>0){if(memory.Length+n>65536)throw new InvalidOperationException("服务响应超限");memory.Write(buffer,0,n);}
  var document=JsonDocument.Parse(memory.ToArray());
  if(!document.RootElement.TryGetProperty("ok",out var ok)||ok.ValueKind!=JsonValueKind.True){document.Dispose();throw new InvalidOperationException("服务未确认操作成功");}
  return document;
 }
 public async Task EnsureNative(CancellationToken ct=default){using var result=await Send("api/status",null,ct);if(!result.RootElement.TryGetProperty("nativeLogin",out var feature)||feature.ValueKind!=JsonValueKind.Object||!feature.TryGetProperty("enabled",out var enabled)||enabled.ValueKind!=JsonValueKind.True||!feature.TryGetProperty("mode",out var mode)||mode.GetString()!="loopback-owner-pid-v1")throw new InvalidOperationException("服务端缺少已确认原生登录能力；拒绝旧登录链");}
 public async Task Register(Credentials c,CancellationToken ct=default){Validate(c);await EnsureNative(ct);using var response=await Send("api/register",c,ct);}
 public async Task<Session> Login(Credentials c,CancellationToken ct=default)
 {
  Validate(c);await EnsureNative(ct);using var response=await Send("api/login",c,ct);var r=response.RootElement.Deserialize<LoginReply>(new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
  if(r.Token is null||r.Token.Length!=32||!r.Token.All(Uri.IsHexDigit)||!string.Equals(r.Account,c.Account,StringComparison.OrdinalIgnoreCase)||r.ChannelPort is <1 or >65535||!IPAddress.TryParse(r.AdvertiseAddress,out var ip)||(!IPAddress.IsLoopback(ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)) throw new InvalidOperationException("登录响应身份/会话/本机端点无效");
  // Channel transport shares the local API bind address; advertiseAddress belongs to game channels.
  return new(r.Account!,r.Token.ToLowerInvariant(),r.ChannelPort,Endpoint.Host);
 }
 public async Task Report(Session session,uint pid,CancellationToken ct=default){using var result=await Send("api/launch-report",new{token=session.Token,account=session.Account,pid,@event="started",detail="native-launcher-1.1.1"},ct);if(!result.RootElement.TryGetProperty("nativeLoginBound",out var bound)||bound.ValueKind!=JsonValueKind.True||!result.RootElement.TryGetProperty("pid",out var actual)||actual.GetUInt32()!=pid)throw new InvalidOperationException("服务端未确认原生账号与客户端进程绑定；不会启动客户端");}
 public void Dispose()=>http.Dispose();
}




