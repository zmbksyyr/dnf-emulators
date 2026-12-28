using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed record GmCdkRole(ushort Id,string Name,int Level,int Job,long Cid);
public sealed record GmCdk(string Code,uint ItemId,uint Count,string ItemName,DateTimeOffset Created,string State,
    string? Account,ushort? CharacterId,string? CharacterName,DateTimeOffset? UsedAt,
    [property:System.Text.Json.Serialization.JsonIgnore] string Scope);

public sealed partial class GmOperationsStore
{
    // 活动表自增 ID 从 1 开始。0 号领取记录按每枚兑换码的独立随机流水去重，流水与码无关。
    private const string CdkOwners="""
        SELECT l.id,l.name,l.level,l.job,l.account,c.id AS cid,r.creation_id
        FROM s9a1_local_entry_characters l JOIN s9a1_accounts a ON a.local_key=l.account AND a.foreign_only=0
        JOIN s9a1_roster r ON r.local_id=l.id
        JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id AND c.account_id=a.native_id
        """;
    private const string CdkView="""
        SELECT k.code,k.item,k.quantity,k.label,k.created,
            CASE g.state WHEN 'delivered' THEN 'used' WHEN 'pending' THEN 'pending' ELSE 'unused' END,
            g.account,g.character_id,g.character_name,CASE WHEN g.state='delivered' THEN g.updated END,k.scope
        FROM s9a1_gm_cdks k LEFT JOIN s9a1_gm_gift_claims g ON g.campaign=0 AND g.scope=k.scope
        """;

    public GmCdkRole[] CdkRoles(string account)
    {
        using var db=Open();
        using var cmd=Command(db,$"SELECT id,name,level,job,cid FROM ({CdkOwners}) WHERE account=@p0 ORDER BY id",account);
        using var r=cmd.ExecuteReader();
        var rows=new List<GmCdkRole>();
        while(r.Read())rows.Add(new(checked((ushort)r.GetInt64(0)),r.GetString(1),r.GetInt32(2),r.GetInt32(3),r.GetInt64(4)));
        return rows.ToArray();
    }
    public string CreateCdk(uint item,uint quantity,string label)
    {
        if(item==0||quantity==0||string.IsNullOrWhiteSpace(label))throw new InvalidDataException("兑换物品无效。");
        using var db=Open();
        string code=Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        Execute(db,"INSERT INTO s9a1_gm_cdks(code,scope,item,quantity,label,created) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",
            code,"cdk:"+Guid.NewGuid().ToString("N"),(long)item,(long)quantity,label,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return code;
    }
    private static GmCdk[] ReadCdks(SqliteConnection db,SqliteTransaction? tx,string suffix,params object?[] args)
    {
        using var cmd=Command(db,CdkView+" "+suffix,args);cmd.Transaction=tx;
        using var r=cmd.ExecuteReader();
        var rows=new List<GmCdk>();
        while(r.Read())rows.Add(new(r.GetString(0),checked((uint)r.GetInt64(1)),checked((uint)r.GetInt64(2)),r.GetString(3),
            Time(r.GetInt64(4)),r.GetString(5),r.IsDBNull(6)?null:r.GetString(6),r.IsDBNull(7)?null:checked((ushort)r.GetInt64(7)),
            r.IsDBNull(8)?null:r.GetString(8),r.IsDBNull(9)?null:Time(r.GetInt64(9)),r.GetString(10)));
        return rows.ToArray();
    }
    public GmCdk[] ListCdks()
    {
        using var db=Open();
        return ReadCdks(db,null,"ORDER BY k.id DESC LIMIT 500");
    }
    public GmCdk[] PendingCdks()
    {
        using var db=Open();
        return ReadCdks(db,null,"WHERE g.state='pending' ORDER BY g.updated");
    }
    public GmCdk ReserveCdk(string account,ushort character,string code)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        // 仅在实际角色已删除或重建时释放旧预留；不能把邮件投到复用同一角色号的新角色。
        using(var clear=Command(db,$"""
            DELETE FROM s9a1_gm_gift_claims AS g WHERE campaign=0 AND state='pending'
            AND scope=(SELECT scope FROM s9a1_gm_cdks WHERE code=@p0)
            AND NOT EXISTS(SELECT 1 FROM ({CdkOwners}) o WHERE o.id=g.character_id AND o.account=g.account AND o.creation_id=g.reason)
            """,code))
        {clear.Transaction=tx;clear.ExecuteNonQuery();}
        using(var claim=Command(db,$"""
            INSERT INTO s9a1_gm_gift_claims(campaign,scope,account,character_id,character_name,is_new,state,reason,updated)
            SELECT 0,k.scope,o.account,o.id,o.name,0,'pending',o.creation_id,@p3 FROM s9a1_gm_cdks k CROSS JOIN ({CdkOwners}) o
            WHERE k.code=@p0 AND o.account=@p1 AND o.id=@p2 ON CONFLICT(campaign,scope) DO NOTHING
            """,code,account,(long)character,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
        {claim.Transaction=tx;claim.ExecuteNonQuery();}
        var result=ReadCdks(db,tx,$"""
            WHERE k.code=@p0 AND g.account=@p1 AND g.character_id=@p2 AND EXISTS(
                SELECT 1 FROM ({CdkOwners}) o WHERE o.id=g.character_id AND o.account=g.account AND o.creation_id=g.reason)
            """,code,account,(long)character).SingleOrDefault();
        if(result==null)throw new InvalidDataException("兑换码无效、已被使用或角色不属于当前账号。");
        tx.Commit();
        return result;
    }
    public void ReleaseCdk(GmCdk row)
    {
        using var db=Open();
        Execute(db,"DELETE FROM s9a1_gm_gift_claims WHERE campaign=0 AND scope=@p0 AND state='pending' AND account=@p1 AND character_id=@p2",
            row.Scope,row.Account,row.CharacterId);
    }
    internal static void CommitCdk(SqliteConnection db,SqliteTransaction tx,LocalGiftMailCommand gift)
    {
        if(gift.Gold!=0||gift.Items.Length!=1)throw new InvalidDataException("兑换邮件附件无效。");
        using var cmd=Command(db,$"""
            UPDATE s9a1_gm_gift_claims AS g SET state='delivered',updated=@p3
            WHERE campaign=0 AND scope=@p0 AND account=@p1 AND character_id=@p2 AND state='pending'
              AND EXISTS(SELECT 1 FROM s9a1_gm_cdks k WHERE k.scope=g.scope AND k.item=@p4 AND k.quantity=@p5)
              AND EXISTS(SELECT 1 FROM ({CdkOwners}) o WHERE o.id=g.character_id AND o.account=g.account AND o.creation_id=g.reason)
            """,gift.Key,gift.Account,(long)gift.Character,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            (long)gift.Items[0].Template,(long)gift.Items[0].Count);
        cmd.Transaction=tx;
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("兑换记录或角色归属已变更，未投递邮件。");
    }
}

public sealed partial class SqliteStateStore : ILocalCdkMailStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCdkMailAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalGiftMailCommand gift,CancellationToken token,LocalGmWebTarget? webTarget=null)
    {
        if(_playersRoot==null||gift.Account!=account.Account||gift.Character!=character.Id||account.Selected?.Id!=character.Id
            ||!next.Receipts.ContainsKey("gm-gift:"+gift.Key)||before.Receipts.ContainsKey("gm-gift:"+gift.Key))
            throw new InvalidDataException("兑换邮件与角色或回执不匹配。");
        return PrepareGameplayChangeCore(account,before,character,next,null,token,cdkMail:gift,webTarget:webTarget);
    }
}
