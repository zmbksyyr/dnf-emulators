using Microsoft.Data.Sqlite;
using Serve100.Game;
using System.Text.Json;
using System.Text.Json.Nodes;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // GM 设置的是此刻的累计秒数，下一次游戏结算只累加提交以后的在线时间。
    public void RebaseOnlineTime(JsonObject document)
    {
        if(document["S9Online"] is JsonObject anchor)anchor["From"]=OnlineClock.GetTimestamp();
    }

    // A native edit and the refresh of S9A1's read models have one commit point.
    // BEGIN IMMEDIATE excludes login between the durable owner check and commit.
    // apply 改原生表；local 改 s9a1_local_* 自有字段，两者都可省。account 是改动所属账号，null 表示全局数据。
    public async Task<T> EditOfflinePlayersAsync<T>(Func<SqliteConnection,SqliteTransaction,T> apply,CancellationToken token,
        string? account=null,Action<SqliteConnection,SqliteTransaction>? local=null,ILocalSkillCatalog? premiumSkills=null)
    {
        if(_playersRoot==null)throw new InvalidDataException("此功能需要 players.sqlite3。");
        await InitializePlayersAsync(token);
        using var db=NewSeparateConnection();
        await db.OpenAsync(token);
        using var tx=await db.BeginWriteAsync(token);
        if(account!=null&&new Db(db,tx).Value("""
            SELECT 1 FROM s9a1_local_entry_accounts WHERE account=@p0 AND (owner IS NOT NULL OR selected_id IS NOT NULL)
            """,account)!=null)
            throw new InvalidDataException("账号刚刚登录或正在切换连接，请刷新后重试。");
        using var scope=account is null?null:LocalAccountContext.Use(account);
        var before=account!=null&&premiumSkills!=null?await ReadLocalSnapshot(db,tx,token):null;
        var (result,_)=await ApplyPlayerEditAsync(db,tx,apply,local,null,token);
        if(before!=null)await ApplyContractChangesAsync(db,tx,before,premiumSkills,token);
        tx.CommitWrite();
        return result;
    }

    /// <summary>在线账号的同一种改动：保留登录归属，重读账号和背包，由账号会话提交并换上新数据。</summary>
    public async ValueTask<ILocalGmLiveWrite> PrepareLiveEditAsync(LocalAccountSnapshot expected,
        Func<SqliteConnection,SqliteTransaction,object?> apply,Action<SqliteConnection,SqliteTransaction>? local,CancellationToken token,
        ILocalSkillCatalog? premiumSkills=null,IReadOnlySet<string>? topics=null)
    {
        if(_playersRoot==null)throw new InvalidDataException("此功能需要 players.sqlite3。");
        SqliteConnection? db=null;SqliteTransaction? tx=null;
        try
        {
            db=await OpenLocal(token,separate:true);
            tx=await db.BeginWriteAsync(token);
            var before=await ReadLocalSnapshot(db,tx,token);
            if(expected.Selected is null)Fence(before,expected);else FenceAssets(before,expected);
            var (result,refreshed)=await ApplyPlayerEditAsync(db,tx,apply,local,expected.Account,token);
            var account=await ApplyContractChangesAsync(db,tx,before,premiumSkills,token);
            if(account.OwnerGuid!=expected.OwnerGuid||account.Epoch!=expected.Epoch||account.Phase!=expected.Phase
                ||account.Selected?.Id!=expected.Selected?.Id)throw new InvalidDataException("不能在线删除或替换正在使用的角色。");
            account=account with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition};
            LocalAssetsSnapshot? assets=null;
            if(account.Selected is not null)
            {
                assets=await ReadAssets(db,tx,account,token);
                LocalAssetsRules.Validate(assets,account);
            }
            var outcome=new LocalGmLiveEditOutcome(account,assets,result,refreshed);
            // 独立栏位不在普通背包里。在同一事务读出，避免借用登录命令导入背包里的其他物品。
            if(account.Selected is {} role&&topics!=null&&(topics.Contains("talisman")||topics.Contains("weiyang")))
            {
                var sql=new Db(db,tx);
                long owner=CompassOwner(sql,account);
                if(topics.Contains("talisman"))
                    outcome=outcome with {Talismans=new(account.OwnerGuid,account.Epoch,role.Id,TalismanRows(sql,owner))};
                if(topics.Contains("weiyang"))
                {
                    long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    outcome=outcome with {Weiyang=new(account,"Inventory",Inventory:ReadCompasses(sql,owner))
                        {Odd=[..WeiyangRows(sql,owner).Where(x=>x.List==47&&x.Valid&&(x.Expires==0||x.Expires>now))]}};
                }
            }
            token.ThrowIfCancellationRequested();
            return new LiveWrite(db,tx,outcome);
        }
        catch(Exception ex)
        {
            try{tx?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException {SqliteErrorCode:5 or 6})throw new InvalidDataException("存档正忙，请重试。",ex);
            throw;
        }
    }

    // 账号契约影响同账号的其他角色。关闭达人时期限会被删除，必须在同一事务中
    // 按游戏的到期规则退还两套技能页的点数，否则下次登录已无法识别这次到期。
    private async Task<LocalAccountSnapshot> ApplyContractChangesAsync(SqliteConnection db,SqliteTransaction tx,
        LocalAccountSnapshot before,ILocalSkillCatalog? skills,CancellationToken token)
    {
        var next=await ReadLocalSnapshot(db,tx,token);
        var now=DateTimeOffset.UtcNow;
        bool diamond=next.Premium.BlackDiamondExpiresAt!=before.Premium.BlackDiamondExpiresAt;
        bool refund=skills!=null&&before.Premium.SkillMasterExpiresAt>0&&next.Premium.SkillMasterExpiresAt==0;
        if(!diamond&&!refund)return next;
        var sql=new Db(db,tx);
        BeginPlayersWrite(db,tx);
        foreach(var role in next.Characters.Where(c=>c.Gameplay.Initialized))
        {
            var profile=role.Gameplay;
            if(diamond)
            {
                var progress=LocalPremiumRules.DiamondFatigue(LocalProgressionRules.RefreshFatigue(profile.Progression,now),next.Premium,now);
                if(progress!=profile.Progression)profile=profile with {Progression=progress};
            }
            if(refund)
                profile=LocalSkillMasterRules.Expire(next with {Selected=role,Premium=next.Premium with {SkillMasterExpiresAt=now.ToUnixTimeSeconds()}},
                    profile,skills!,now);
            if(ReferenceEquals(profile,role.Gameplay))continue;
            sql.Execute("""
                UPDATE s9a1_local_entry_characters SET revision=revision+1,
                  gameplay_json=json_set(gameplay_json,'$.Progression',json(@p1),'$.Skills',json(@p2),'$.SkillStyles',json(@p3))
                WHERE id=@p0
                """,role.Id,JsonSerializer.Serialize(profile.Progression),JsonSerializer.Serialize(profile.Skills),JsonSerializer.Serialize(profile.SkillStyles));
        }
        FlushPlayers(db,tx,token);
        return await ReadLocalSnapshot(db,tx,token);
    }

    private async Task<(T Result,bool Refreshed)> ApplyPlayerEditAsync<T>(SqliteConnection db,SqliteTransaction tx,
        Func<SqliteConnection,SqliteTransaction,T> apply,Action<SqliteConnection,SqliteTransaction>? local,string? live,CancellationToken token)
    {
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null)
            throw new InvalidDataException("发现外部存档修改，请正常重启后再编辑。");
        ValidateExtensions(sql);
        token.ThrowIfCancellationRequested();
        var result=apply(db,tx);
        bool refreshed=sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null;
        if(refreshed)await RefreshPlayersAsync(db,tx,false,token,edited:true,live:live);
        if(local!=null)
        {
            BeginPlayersWrite(db,tx);
            local(db,tx);
            FlushPlayers(db,tx,token);
        }
        if(sql.Value("PRAGMA foreign_key_check")!=null)throw new InvalidDataException("存在未关联的存档记录，已取消。");
        token.ThrowIfCancellationRequested();
        return (result,refreshed);
    }

    private sealed class LiveWrite(SqliteConnection db,SqliteTransaction tx,LocalGmLiveEditOutcome outcome):ILocalGmLiveWrite
    {
        private readonly AssetsWrite _write=new(db,tx,outcome.Account,outcome.Assets!);
        public LocalGmLiveEditOutcome Outcome=>outcome;
        public void Commit()=>_write.Commit();
        public void Dispose()=>_write.Dispose();
    }
}
