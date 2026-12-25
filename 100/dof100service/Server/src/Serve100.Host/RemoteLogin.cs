using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>
/// 外网登录：登录器先走 HTTP 用账号密码换一张登录令牌，令牌写进 TCLS 票据的 32 位会话串，
/// 客户端游戏登录 1/1 原样带上来，服务端按令牌认出账号并绑定到会话。账号密码存在独立的 runtime/data/accounts.db，
/// 不进游戏存档库的版本化 schema。令牌只在内存里，服务端重启后重新登录即可。
/// </summary>
public sealed class RemoteAccounts
{
    public const int TicketHexLength=32;
    private const int Iterations=100_000;
    private readonly string _connection;
    private readonly ConcurrentDictionary<string,(string Account,DateTimeOffset Expires)> _tickets=new(StringComparer.Ordinal);
    public TimeSpan TicketLifetime {get;}

    public RemoteAccounts(string databasePath,TimeSpan ticketLifetime)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connection=new SqliteConnectionStringBuilder{DataSource=databasePath,Mode=SqliteOpenMode.ReadWriteCreate}.ToString();
        TicketLifetime=ticketLifetime;
        using var db=Open();using var command=db.CreateCommand();
        command.CommandText="""
            CREATE TABLE IF NOT EXISTS remote_accounts(
                account TEXT PRIMARY KEY, salt BLOB NOT NULL, hash BLOB NOT NULL, iterations INTEGER NOT NULL,
                created INTEGER NOT NULL, last_login INTEGER NULL, last_address TEXT NULL);
            """;
        command.ExecuteNonQuery();
    }
    private SqliteConnection Open(){var db=new SqliteConnection(_connection);db.Open();return db;}

    public int Count(){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM remote_accounts";return Convert.ToInt32(c.ExecuteScalar());}

    public enum Result {Ok,BadInput,Exists,NotFound,WrongPassword}

    internal static (byte[] Salt,byte[] Hash,int Rounds) NewCredentials(string account,string password)
    {
        if(!LocalAccountContext.ValidName(account)||account==LocalAccountSnapshot.LocalAccount||!ValidPassword(password))
            throw new InvalidDataException("仅限注册账号：账号用 2～16 位小写字母、数字、下划线，密码 4～64 位。单机 local 不使用密码。");
        byte[] salt=RandomNumberGenerator.GetBytes(16);
        return (salt,Hash(password,salt,Iterations),Iterations);
    }

    internal void ResetPassword(string account,string password)
    {
        var credential=NewCredentials(account,password);
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="UPDATE remote_accounts SET salt=$s,hash=$h,iterations=$i WHERE account=$a";
        c.Parameters.AddWithValue("$s",credential.Salt);c.Parameters.AddWithValue("$h",credential.Hash);
        c.Parameters.AddWithValue("$i",credential.Rounds);c.Parameters.AddWithValue("$a",account);
        if(c.ExecuteNonQuery()!=1)throw new InvalidDataException("该角色所属账号未注册登录密码。");
        RevokeTickets(account);
    }
    /// <summary>玩家自己改密码：先核对原密码。改完旧令牌全部作废。</summary>
    public Result ChangePassword(string account,string oldPassword,string newPassword)
    {
        if(!ValidPassword(newPassword))return Result.BadInput;
        var (result,_,_)=Login(account,oldPassword,null,autoRegister:false);
        if(result==Result.Ok)ResetPassword(account,newPassword);
        return result;
    }
    internal void RevokeTickets(string account)
    {
        foreach(var entry in _tickets)
            if(entry.Value.Account==account)_tickets.TryRemove(entry.Key,out _);
    }

    public Result Register(string account,string password)
    {
        if(!LocalAccountContext.ValidName(account)||account==LocalAccountSnapshot.LocalAccount||!ValidPassword(password))return Result.BadInput;
        byte[] salt=RandomNumberGenerator.GetBytes(16);
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="INSERT INTO remote_accounts(account,salt,hash,iterations,created) VALUES($a,$s,$h,$i,$t) ON CONFLICT(account) DO NOTHING";
        c.Parameters.AddWithValue("$a",account);c.Parameters.AddWithValue("$s",salt);c.Parameters.AddWithValue("$h",Hash(password,salt,Iterations));
        c.Parameters.AddWithValue("$i",Iterations);c.Parameters.AddWithValue("$t",DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return c.ExecuteNonQuery()==1?Result.Ok:Result.Exists;
    }

    public (Result Result,string? Ticket,DateTimeOffset Expires) Login(string account,string password,string? address,bool autoRegister)
    {
        if(!LocalAccountContext.ValidName(account)||account==LocalAccountSnapshot.LocalAccount||!ValidPassword(password))return (Result.BadInput,null,default);
        byte[]? salt=null,hash=null;int iterations=0;
        using(var db=Open())using(var c=db.CreateCommand())
        {
            c.CommandText="SELECT salt,hash,iterations FROM remote_accounts WHERE account=$a";c.Parameters.AddWithValue("$a",account);
            using var r=c.ExecuteReader();
            if(r.Read()){salt=(byte[])r.GetValue(0);hash=(byte[])r.GetValue(1);iterations=r.GetInt32(2);}
        }
        if(hash is null)
        {
            if(!autoRegister)return (Result.NotFound,null,default);
            var registered=Register(account,password);
            if(registered!=Result.Ok)return Login(account,password,address,autoRegister:false);
        }
        else if(iterations==0)
        {
            // A21 迁移来的账号存的是原来的 MD5；第一次登录成功后换成新格式。
            if(hash.Length!=16||!CryptographicOperations.FixedTimeEquals(hash,MD5.HashData(Encoding.UTF8.GetBytes(password))))
                return (Result.WrongPassword,null,default);
            byte[] fresh=RandomNumberGenerator.GetBytes(16);
            using var db=Open();using var c=db.CreateCommand();
            c.CommandText="UPDATE remote_accounts SET salt=$s,hash=$h,iterations=$i WHERE account=$a AND iterations=0";
            c.Parameters.AddWithValue("$s",fresh);c.Parameters.AddWithValue("$h",Hash(password,fresh,Iterations));
            c.Parameters.AddWithValue("$i",Iterations);c.Parameters.AddWithValue("$a",account);c.ExecuteNonQuery();
        }
        else if(!CryptographicOperations.FixedTimeEquals(hash,Hash(password,salt!,iterations)))return (Result.WrongPassword,null,default);
        using(var db=Open())using(var c=db.CreateCommand())
        {
            c.CommandText="UPDATE remote_accounts SET last_login=$t,last_address=$ip WHERE account=$a";
            c.Parameters.AddWithValue("$t",DateTimeOffset.UtcNow.ToUnixTimeSeconds());c.Parameters.AddWithValue("$ip",(object?)address??DBNull.Value);
            c.Parameters.AddWithValue("$a",account);c.ExecuteNonQuery();
        }
        Purge();
        string ticket=Convert.ToHexString(RandomNumberGenerator.GetBytes(TicketHexLength/2)).ToLowerInvariant();
        var expires=DateTimeOffset.UtcNow+TicketLifetime;
        _tickets[ticket]=(account,expires);
        return (Result.Ok,ticket,expires);
    }

    /// <summary>令牌 → 账号。令牌在有效期内可重复使用：同一次游戏里切频道、回选角都会带同一个令牌重连。</summary>
    public string? Resolve(string? ticket)
    {
        if(ticket is null||!_tickets.TryGetValue(ticket,out var entry))return null;
        if(entry.Expires<DateTimeOffset.UtcNow){_tickets.TryRemove(ticket,out _);return null;}
        return entry.Account;
    }

    /// <summary>本机控制台在开服前写入的一次性登录票据：让客户端在服务端加载期间先启动。</summary>
    public static void ImportPreissued(string root, RemoteAccounts accounts)
    {
        string path=Path.Combine(root,"runtime","login-preissue.txt");
        try
        {
            if(!File.Exists(path))return;
            string[] lines=File.ReadAllLines(path);
            File.Delete(path);
            if(lines.Length<2)return;
            accounts.SeedTicket(lines[0].Trim(),lines[1].Trim(),TimeSpan.FromMinutes(10));
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    /// <summary>只接受已注册账号 + 32 位小写十六进制；密码校验仍由控制台在本机完成。</summary>
    public bool SeedTicket(string account,string ticket,TimeSpan lifetime)
    {
        if(!LocalAccountContext.ValidName(account)||account==LocalAccountSnapshot.LocalAccount
            ||ticket.Length!=TicketHexLength||!ticket.All(Uri.IsHexDigit))return false;
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT count(*) FROM remote_accounts WHERE account=$a";c.Parameters.AddWithValue("$a",account);
        if(Convert.ToInt32(c.ExecuteScalar())!=1)return false;
        Purge();
        _tickets[ticket.ToLowerInvariant()]=(account,DateTimeOffset.UtcNow+lifetime);
        return true;
    }

    private void Purge(){var now=DateTimeOffset.UtcNow;foreach(var pair in _tickets)if(pair.Value.Expires<now)_tickets.TryRemove(pair.Key,out _);}

    private static bool ValidPassword(string? password)=>password is {Length:>=4 and <=64};
    private static byte[] Hash(string password,byte[] salt,int iterations)=>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password),salt,iterations,HashAlgorithmName.SHA256,32);

    /// <summary>从原生 1/1 登录请求体里取出 TCLS 会话串：u32 长度 32 + 32 个十六进制字符。</summary>
    public static string? ReadTicket(ReadOnlySpan<byte> body)
    {
        for(int i=0;i+4+TicketHexLength<=body.Length&&i<64;i++)
        {
            if(BinaryPrimitives.ReadUInt32LittleEndian(body[i..])!=TicketHexLength)continue;
            var text=body.Slice(i+4,TicketHexLength);
            bool hex=true;foreach(byte b in text)if(!Uri.IsHexDigit((char)b)){hex=false;break;}
            if(hex)return Encoding.ASCII.GetString(text).ToLowerInvariant();
        }
        return null;
    }
}

/// <summary>登录器访问的 HTTP 接口（/api/register、/api/login、/api/change-password）。监听 Server:Address:Server:HttpPort，并受来源白名单约束。</summary>
public sealed class RemoteLoginHttpService(ServerOptions options,RemoteAccounts accounts,ILogger<RemoteLoginHttpService> log) : IHostedService
{
    private WebApplication? _app;
    private readonly RemoteLoginLimiter _limiter=new(TimeProvider.System);
    public sealed record Credentials(string? Account,string? Password);
    public sealed record PasswordChange(string? Account,string? OldPassword,string? NewPassword);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[]});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Parse(options.Address),options.HttpPort));
        var app=builder.Build();
        var filter=new RemoteAddressFilter(options.AllowedRemoteAddresses);
        app.Use(async (context,next)=>
        {
            var remote=context.Connection.RemoteIpAddress;
            if(remote is null||!filter.Allows(new IPEndPoint(remote,context.Connection.RemotePort)))
            {
                log.LogWarning("RemoteAddressRejected Http {Remote}",remote);
                context.Response.StatusCode=403;
                await context.Response.WriteAsJsonAsync(new {ok=false,message=$"本机公网 IP {remote?.MapToIPv4()} 不在服务器白名单里，请让服主放行"});
                return;
            }
            await next(context);
        });
        app.MapGet("/api/health",()=>Results.Json(new {ok=true,channelPort=options.ChannelPort,advertise=options.AdvertisedAddress,accounts=accounts.Count()}));
        app.MapPost("/api/register",async (HttpContext context)=>
        {
            var c=await Read(context);if(c is null)return Results.BadRequest(new {ok=false,message="请求格式错误"});
            var from=context.Connection.RemoteIpAddress;
            if(!_limiter.TryRegister(from))return Busy();
            var r=accounts.Register(c.Account!.Trim(),c.Password!);
            log.LogInformation("RemoteRegister {Account} {Result} {Remote}",c.Account,r,context.Connection.RemoteIpAddress);
            return r switch
            {
                RemoteAccounts.Result.Ok=>Results.Json(new {ok=true}),
                RemoteAccounts.Result.Exists=>Results.Json(new {ok=false,message="账号已存在"},statusCode:409),
                _=>Results.Json(new {ok=false,message="账号需 2~16 位小写字母/数字/下划线，密码 4~64 位"},statusCode:400),
            };
        });
        app.MapPost("/api/login",async (HttpContext context)=>
        {
            var c=await Read(context);if(c is null)return Results.BadRequest(new {ok=false,message="请求格式错误"});
            var from=context.Connection.RemoteIpAddress;string account=c.Account!.Trim();
            if(!_limiter.Allows(from,account)){log.LogWarning("RemoteLoginLimited {Account} {Remote}",account,from);return Busy();}
            var (r,ticket,expires)=accounts.Login(c.Account!.Trim(),c.Password!,context.Connection.RemoteIpAddress?.ToString(),options.AutoRegister);
            _limiter.Record(from,account,r is RemoteAccounts.Result.Ok);
            log.LogInformation("RemoteLogin {Account} {Result} {Remote}",c.Account,r,context.Connection.RemoteIpAddress);
            return r switch
            {
                RemoteAccounts.Result.Ok=>Results.Json(new {ok=true,ticket,expiresAt=expires,channelPort=options.ChannelPort}),
                RemoteAccounts.Result.NotFound=>Results.Json(new {ok=false,message="账号不存在，请先注册"},statusCode:404),
                RemoteAccounts.Result.WrongPassword=>Results.Json(new {ok=false,message="密码错误"},statusCode:401),
                _=>Results.Json(new {ok=false,message="账号需 2~16 位小写字母/数字/下划线，密码 4~64 位"},statusCode:400),
            };
        });
        app.MapPost("/api/change-password",async (HttpContext context)=>
        {
            var c=await Read<PasswordChange>(context);
            if(c is not {Account:not null,OldPassword:not null,NewPassword:not null})return Results.BadRequest(new {ok=false,message="请求格式错误"});
            var from=context.Connection.RemoteIpAddress;string account=c.Account.Trim();
            if(!_limiter.Allows(from,account))return Busy();
            var r=accounts.ChangePassword(account,c.OldPassword,c.NewPassword);
            _limiter.Record(from,account,r is RemoteAccounts.Result.Ok);
            log.LogInformation("RemotePasswordChange {Account} {Result} {Remote}",account,r,from);
            return r switch
            {
                RemoteAccounts.Result.Ok=>Results.Json(new {ok=true}),
                RemoteAccounts.Result.NotFound=>Results.Json(new {ok=false,message="账号不存在，请先注册"},statusCode:404),
                RemoteAccounts.Result.WrongPassword=>Results.Json(new {ok=false,message="原密码不对"},statusCode:401),
                _=>Results.Json(new {ok=false,message="账号需 2~16 位小写字母/数字/下划线，密码 4~64 位"},statusCode:400),
            };
        });
        await app.StartAsync(cancellationToken);
        _app=app;
        log.LogInformation("ListenerReady Http {Address} {Port}",options.Address,options.HttpPort);
    }

    private static IResult Busy()=>Results.Json(new {ok=false,message="尝试次数过多，请 10 分钟后再试"},statusCode:429);

    private static async Task<Credentials?> Read(HttpContext context)=>
        await Read<Credentials>(context) is {Account:not null,Password:not null} c?c:null;

    private static async Task<T?> Read<T>(HttpContext context) where T:class
    {
        try
        {
            return await System.Text.Json.JsonSerializer.DeserializeAsync<T>(context.Request.Body,
                new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true},context.RequestAborted);
        }
        catch(System.Text.Json.JsonException){return null;}
    }

    public async Task StopAsync(CancellationToken cancellationToken){if(_app is not null)await _app.StopAsync(cancellationToken);}
}
