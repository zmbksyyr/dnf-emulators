using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 拍卖行机器人用到的存储操作。
/// 机器人卖家使用保留账号 <see cref="AuctionBotAccount"/>（不写入账号库，无法登录），
/// 挂牌直接写入 s9a1_auction_listing，与玩家挂牌共用搜索、购买、筛选。
/// </summary>
public sealed partial class SqliteStateStore
{
    public const string AuctionBotAccount="system_auction_bot";
    public const string AuctionBotSellerName="系统商会";

    /// <summary>机器人维护用的独立连接（不参与玩家会话写队列）。</summary>
    public SqliteConnection OpenAuxiliaryConnection()
    {
        var db=new SqliteConnection(_connectionString){DefaultTimeout=30};
        db.Open();
        return db;
    }

    /// <summary>建立拍卖行的表。没有玩家打开过拍卖行时，机器人也要能读取配置和在架数量。</summary>
    public Task OpenAuctionBotStorageAsync(CancellationToken token)=>OpenAuctionAsync(token);

    /// <summary>确保机器人卖家账号与角色行存在（s9a1_auction_listing.seller 有外键约束）。只在实际挂牌前调用。</summary>
    public async Task EnsureAuctionBotSellerAsync(CancellationToken token)
    {
        using var db=await OpenLocal(token);
        using var tx=await db.BeginWriteAsync(token);
        long now=AuctionNow();
        using(var account=db.CreateCommand())
        {
            account.Transaction=tx;
            account.CommandText="INSERT OR IGNORE INTO s9a1_local_entry_accounts(account,phase) VALUES($account,5)";
            account.Parameters.AddWithValue("$account",AuctionBotAccount);
            account.ExecuteNonQuery();
        }
        using(var character=db.CreateCommand())
        {
            character.Transaction=tx;
            character.CommandText="""
                INSERT INTO s9a1_local_entry_characters(account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                    resource_hash,town,area,x,y,direction,state,wire_tail)
                SELECT $account,0,$name,$name,0,1,$created,0,'{}',$hash,38,0,0,0,0,0,0
                WHERE NOT EXISTS(SELECT 1 FROM s9a1_local_entry_characters WHERE account=$account)
                """;
            character.Parameters.AddWithValue("$account",AuctionBotAccount);
            character.Parameters.AddWithValue("$name",AuctionBotSellerName);
            character.Parameters.AddWithValue("$created",now);
            character.Parameters.AddWithValue("$hash",new string('0',64));
            character.ExecuteNonQuery();
        }
        tx.CommitWrite();
    }

    /// <summary>机器人装备补货校验：返回是否允许拍卖，以及是否需要按“封装装备”生成实例。</summary>
    public (bool Ok, bool Sealed, string Reason) AuctionBotEquipmentRule(uint templateId)
    {
        if(_currentCarryPolicy is not ILocalPlayerMailPolicy policy)return (false,false,"交易规则尚未就绪");
        var definition=policy.Attachment(templateId);
        if(definition is null)return (false,false,"物品交易规则不可用");
        return definition.Rule switch
        {
            LocalMailAttachmentRule.Free=>(true,false,""),
            LocalMailAttachmentRule.Sealed=>(true,true,""),
            LocalMailAttachmentRule.Account=>(false,false,"账号绑定物品不能拍卖"),
            LocalMailAttachmentRule.TradeLimit=>(false,false,"带有交易次数限制的装备当前服务端不支持拍卖"),
            _=>(false,false,"该装备的交易类型当前服务端不支持拍卖"),
        };
    }

    /// <summary>写入一条机器人挂牌并同步写入筛选属性。</summary>
    public async Task<long> InsertBotAuctionListingAsync(LocalItemAsset item,uint quantity,uint unitPrice,int listingHours,CancellationToken token)
    {
        if(_currentCarryPolicy is not ILocalPlayerMailPolicy policy)throw new InvalidDataException("Auction trade policy unavailable");
        if(item.Template.TemplateId==0||quantity==0||unitPrice==0||item.Count<quantity)
            throw new InvalidDataException("Auction bot listing requires an item and valid price");
        if(item.Template.Kind!=LocalItemKind.Stackable&&(quantity!=1||item.Count!=1))
            throw new InvalidDataException("Auction bot equipment listing requires a single item");
        if(listingHours is <1 or >24*30)throw new InvalidDataException("Auction bot listing duration is invalid");
        uint total=checked(unitPrice*quantity);
        if(total>int.MaxValue)throw new InvalidDataException("Auction bot listing total exceeds range");
        var traits=AuctionTraits(item,policy);
        string frozen=JsonSerializer.Serialize(item with {InstanceId=Guid.Empty,Count=quantity});
        using var db=await OpenLocal(token);
        using var tx=await db.BeginWriteAsync(token);
        long seller=0;
        using(var find=db.CreateCommand())
        {
            find.Transaction=tx;
            find.CommandText="SELECT id FROM s9a1_local_entry_characters WHERE account=$account";
            find.Parameters.AddWithValue("$account",AuctionBotAccount);
            if(find.ExecuteScalar() is long id)seller=id;
        }
        if(seller==0)throw new InvalidDataException("Auction bot seller is unavailable");
        long now=AuctionNow(),expires=now+listingHours*3600L;
        long listing;
        using(var insert=db.CreateCommand())
        {
            insert.Transaction=tx;
            insert.CommandText="""
                INSERT INTO s9a1_auction_listing(seller,template,item,quantity,total,expires,proceeds)
                VALUES($seller,$template,$item,$quantity,$total,$expires,0);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$seller",seller);
            insert.Parameters.AddWithValue("$template",checked((long)item.Template.TemplateId));
            insert.Parameters.AddWithValue("$item",frozen);
            insert.Parameters.AddWithValue("$quantity",checked((long)quantity));
            insert.Parameters.AddWithValue("$total",checked((long)total));
            insert.Parameters.AddWithValue("$expires",expires);
            listing=Convert.ToInt64(insert.ExecuteScalar());
        }
        using(var insert=db.CreateCommand())
        {
            insert.Transaction=tx;
            insert.CommandText="INSERT INTO s9a1_auction_traits(listing,family,branch,leaf,rarity,min_level,upgrade,forge) VALUES($listing,$family,$branch,$leaf,$rarity,$level,$upgrade,$forge)";
            insert.Parameters.AddWithValue("$listing",listing);
            insert.Parameters.AddWithValue("$family",traits.Family);
            insert.Parameters.AddWithValue("$branch",traits.Branch);
            insert.Parameters.AddWithValue("$leaf",traits.Leaf);
            insert.Parameters.AddWithValue("$rarity",traits.Rarity);
            insert.Parameters.AddWithValue("$level",traits.Level);
            insert.Parameters.AddWithValue("$upgrade",traits.Upgrade);
            insert.Parameters.AddWithValue("$forge",traits.Forge);
            insert.ExecuteNonQuery();
        }
        tx.CommitWrite();
        return listing;
    }

    /// <summary>一键下架机器人挂牌（itemId=0 全部下架），不涉及任何金币或邮件。</summary>
    public int DelistBotAuctionListings(uint itemId)
    {
        using var db=OpenAuxiliaryConnection();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            DELETE FROM s9a1_auction_listing
            WHERE seller=(SELECT id FROM s9a1_local_entry_characters WHERE account=$account)
              AND ($item=0 OR template=$item)
            """;
        cmd.Parameters.AddWithValue("$account",AuctionBotAccount);
        cmd.Parameters.AddWithValue("$item",checked((long)itemId));
        return cmd.ExecuteNonQuery();
    }

    /// <summary>清理过期或已售空的机器人挂牌。</summary>
    public int SweepExpiredBotAuctionListings(long now)
    {
        using var db=OpenAuxiliaryConnection();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            DELETE FROM s9a1_auction_listing
            WHERE seller=(SELECT id FROM s9a1_local_entry_characters WHERE account=$account)
              AND (expires<=$now OR quantity<=0)
            """;
        cmd.Parameters.AddWithValue("$account",AuctionBotAccount);
        cmd.Parameters.AddWithValue("$now",now);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>机器人回收：买走一条纯一口价玩家挂牌，金币记入卖家待领取收益，道具销毁。</summary>
    public async Task<bool> RecycleAuctionListingAsync(long listing,uint quantity,uint total,CancellationToken token)
    {
        using var db=await OpenLocal(token);
        using var tx=await db.BeginWriteAsync(token);
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            UPDATE s9a1_auction_listing
            SET quantity=0,total=0,proceeds=proceeds+$paid
            WHERE id=$listing AND quantity=$quantity AND total=$total AND expires>$now
              AND seller<>(SELECT id FROM s9a1_local_entry_characters WHERE account=$bot)
              AND NOT EXISTS(SELECT 1 FROM s9a1_auction_bid WHERE listing=$listing)
            """;
        cmd.Parameters.AddWithValue("$listing",listing);
        cmd.Parameters.AddWithValue("$quantity",checked((long)quantity));
        cmd.Parameters.AddWithValue("$total",checked((long)total));
        cmd.Parameters.AddWithValue("$paid",checked((long)total));
        cmd.Parameters.AddWithValue("$now",AuctionNow());
        cmd.Parameters.AddWithValue("$bot",AuctionBotAccount);
        bool changed=cmd.ExecuteNonQuery()==1;
        if(changed)tx.CommitWrite();
        return changed;
    }
}
