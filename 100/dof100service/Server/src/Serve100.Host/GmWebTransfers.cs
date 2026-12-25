using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    internal RemoteAccounts? LoginAccounts {get;init;}
    internal bool SinglePlayerProfiles {get;init;}
    internal LocalGuildService? Guilds {get;init;}
    private string RestoreDirectory=>Path.Combine(root,"runtime","gm-restore");
    private string SaveItemRestorePoint(SqliteConnection db,SqliteTransaction tx,long local,bool includeShared)
    {
        var identity=Identify(db,tx,local);
        string[] groups=["gear","bag","storage","avatar","pet",..includeShared?new[]{"materials","vault"}:Array.Empty<string>()];
        return SaveRestorePoint(new GmRoleArchive(db,tx).Capture(identity.Account,local,groups),local);
    }
    private string SaveRestorePoint(GmRoleArchive.Pack pack,long local)
    {
        string file=$"role-{local}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.gm100";
        Directory.CreateDirectory(RestoreDirectory);
        using var stream=new FileStream(Path.Combine(RestoreDirectory,file),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(GmRoleArchive.Encode(pack));stream.Flush(true);
        return file;
    }
    private void MapTransfers(WebApplication web)
    {
        web.MapPost("/api/transfer/{action}",(string action,HttpContext context,CancellationToken token)=>Transfer(action,context,token));
    }
    private async Task<IResult> Transfer(string action,HttpContext context,CancellationToken token)
    {
        if(!NativeEditing||!operators.LocalGmEnabled||context.Connection.RemoteIpAddress is not {} ip||!IPAddress.IsLoopback(ip)
            ||context.Request.Host.Host is not ("localhost" or "127.0.0.1"))return Error("请通过本机已授权的 GM 管理存档。",403);
        try
        {
            if(context.Request.ContentLength>26*1024*1024)return Error("备份文件过大。",413);
            if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} input)return Error("无效请求。");
            var account=Text(input,"account")??"";
            long local=Number(input,"local");
            var groups=TryGet(input,"groups",out var g)?g.Deserialize<string[]>()??[]:Array.Empty<string>();
            string loginFile=Path.Combine(Path.GetDirectoryName(database)!,"accounts.db");
            if(action=="provision-accounts")
            {
                await store!.ProvisionRegisteredAccountsAsync(loginFile,token);
                return JsonResult(new {message="已同步注册账号的存档身份。"});
            }
            if(action=="play-profile")
            {
                // GmWebAccess 已验证管理凭据；网页登录 Cookie 不用于控制台登录。
                if(!SinglePlayerProfiles||!RequireAccessPassword||LoginAccounts==null||!context.Request.Headers.ContainsKey("X-GM-Password"))
                    return Error("仅限本机控制台在单机模式下选择账号。",403);
                using var db=Open();using var tx=db.BeginTransaction(deferred:true);
                if(Scalar(db,tx,"SELECT 1 FROM s9a1_accounts WHERE local_key=@p0 AND foreign_only=0",account)==null)
                    return Error("请选择本服已注册的单机账号。",404);
                if(operators.Sessions.Any(s=>s.Snapshot.Active&&s.Snapshot.Get<LocalAccountSnapshot>() is {} a&&LocalEntryRules.Owns(a,s.Id,account)))
                    return Error("该账号已在游戏中，请选择另一个账号。",409);
                var ticket=LoginAccounts.OpenSinglePlayerProfile(account);
                log.LogInformation("SinglePlayerProfileOpened {Account}",account);
                return JsonResult(new {ok=true,ticket});
            }
            if(action=="password")
            {
                using var db=Open();using var tx=db.BeginTransaction(deferred:true);
                // 新注册的账号可能尚未创建存档。ResetPassword 只更新已有的注册行，且会撤销登录票据。
                if(account==LocalAccountSnapshot.LocalAccount||
                    Scalar(db,tx,"SELECT 1 FROM s9a1_accounts WHERE local_key=@p0 AND foreign_only<>0",account)!=null)
                    return Error("仅能改本服已注册账号的密码。");
                (LoginAccounts??new RemoteAccounts(loginFile,TimeSpan.FromHours(1))).ResetPassword(account,Text(input,"password")??"");
                return JsonResult(new {message="新密码已保存，原登录票据已失效。"});
            }
            if(action is "rename" or "bind-legacy")
            {
                bool bindLegacy=action=="bind-legacy";
                string renamed=Text(input,"target")??"";
                if(bindLegacy!=(account==LocalAccountSnapshot.LocalAccount))
                    return Error(bindLegacy?"仅可绑定旧版单机存档。":"旧版单机账号不能直接改名。",409);
                if(!LocalAccountContext.ValidName(renamed)||renamed==LocalAccountSnapshot.LocalAccount||renamed==account)
                    return Error("请输入新的账号名：2～16 位小写字母、数字或下划线。");
                var logins=LoginAccounts??new RemoteAccounts(loginFile,TimeSpan.FromHours(1));
                if(bindLegacy)
                {
                    await store!.BindLegacyPlayersAccountAsync(Number(input,"legacyUid"),renamed,loginFile,token);
                    logins.RevokeTickets(renamed);
                }
                else await store!.RenamePlayersAccountAsync(account,renamed,loginFile,token);
                logins.RevokeTickets(account);
                if(Guilds!=null)await Guilds.RenameAccountAsync(account,renamed);
                if(bindLegacy)
                {
                    log.LogInformation("GmLegacyAccountBound {Target}",renamed);
                    return JsonResult(new {message=$"旧版单机角色已绑定到注册账号「{renamed}」。"});
                }
                log.LogInformation("GmAccountRenamed {Account} {Target}",account,renamed);
                return JsonResult(new {message=$"账号「{account}」已改为「{renamed}」，密码不变，请用新账号登录。"});
            }
            GmRoleArchive.Pack pack;
            if(action is "clone" or "export")
            {
                if(action=="clone"){local=0;groups=[..GmRoleArchive.Personal,..GmRoleArchive.Shared];}
                using var db=Open();using var tx=db.BeginTransaction(deferred:true);
                pack=new GmRoleArchive(db,tx).Capture(account,local,groups);
                if(action=="export")return JsonResult(new {data=GmRoleArchive.Encode(pack),count=pack.Roles.Length});
            }
            else if(action is "preview" or "import")
            {
                pack=GmRoleArchive.Decode(Convert.FromBase64String(Text(input,"data")??""));
                if(action=="preview")
                    return JsonResult(new {groups=pack.Groups,roles=pack.Roles.Select(r=>new{r.Name,r.Level,job=JobNames[r.Job],
                        items=r.Data.Tables.Where(k=>k.Key.EndsWith("_assets",StringComparison.Ordinal)).Sum(k=>k.Value.Count),
                        special=r.Data.Gameplay["SpecialAssets"]?["Items"]?.AsArray().Count??0})});
            }
            else return NotFound();
            bool clone=action=="clone";
            string target=clone?Text(input,"target")??"":account;
            if(!LocalAccountContext.ValidName(target))return Error("请输入 2～16 位小写字母、数字或下划线作为账号。");
            var credentials=clone?RemoteAccounts.NewCredentials(target,Text(input,"password")??""):default;
            if(clone&&LoginAccounts==null)_=new RemoteAccounts(loginFile,TimeSpan.FromHours(1));
            if(!clone&&Text(input,"mode") is not ("new" or "overwrite"))return Error("请选择新增或覆盖。");
            bool overwrite=!clone&&Text(input,"mode")=="overwrite";
            if(overwrite&&local<=0)return Error("请选择要覆盖的角色。");
            int index=clone?-1:checked((int)Number(input,"index",-1));
            if(index< -1||index>=pack.Roles.Length||overwrite&&index<0)return Error("请选择要导入的源角色。");
            GmRoleArchive.CheckGroups(groups);
            if(groups.Except(pack.Groups).Any())return Error("备份中没有所选分类。");
            var result=await store!.TransferPlayersAsync(target,clone?loginFile:null,(db,tx)=>
            {
                if(clone)
                {
                    using var create=Command(db,tx,"""
                        INSERT INTO gm_login.remote_accounts(account,salt,hash,iterations,created)
                        VALUES(@p0,@p1,@p2,@p3,@p4) ON CONFLICT(account) DO NOTHING
                        """,target,credentials.Salt!,credentials.Hash!,credentials.Rounds,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    if(create.ExecuteNonQuery()!=1)throw new InvalidDataException("该登录账号已存在，请换一个新账号。");
                }
                var archive=new GmRoleArchive(db,tx);
                string? backup=null;
                if(overwrite)
                {
                    var id=Identify(db,tx,local);
                    if(id.Account!=target||Text(input,"revision")!=id.Revision.ToString())
                        throw new InvalidDataException("目标角色已变化，请重新选择。");
                    backup=SaveRestorePoint(archive.Capture(target,local,[..GmRoleArchive.Personal,..groups.Intersect(GmRoleArchive.Shared)]),local);
                }
                else if(!clone&&groups.Intersect(GmRoleArchive.Shared).Any()
                    &&Scalar(db,tx,"SELECT 1 FROM s9a1_local_entry_characters WHERE account=@p0 LIMIT 1",target)!=null)
                    backup=SaveRestorePoint(archive.Capture(target,0,groups.Intersect(GmRoleArchive.Shared).ToArray()),0);
                var ids=archive.Apply(target,overwrite?local:0,pack,index,groups);
                return new {characterId=ids.FirstOrDefault(),count=ids.Length,backup,message=(clone?"已克隆账号":overwrite?"已覆盖所选角色":"已新增角色")+
                    $"，共 {ids.Length} 个角色。"+(backup==null?"":" 恢复文件：runtime/gm-restore/"+backup)};
            },token);
            return JsonResult(result);
        }
        catch(InvalidDataException ex){return Error(ex.Message,409);}
        catch(Exception ex) when(ex is FormatException or IOException or SqliteException or InvalidOperationException or JsonException
            or ArgumentException or OverflowException or KeyNotFoundException or NullReferenceException or UnauthorizedAccessException or InvalidCastException)
        {
            log.LogWarning("GM transfer rejected {Action} {Type}",action,ex.GetType().Name);
            return Error("备份格式、存档版本或数据不兼容，操作未完成。",409);
        }
    }
}
