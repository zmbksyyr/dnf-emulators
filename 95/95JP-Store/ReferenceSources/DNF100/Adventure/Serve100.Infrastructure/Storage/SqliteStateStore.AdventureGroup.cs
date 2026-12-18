using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// 冒险团（新版 adventurersystem2018）账号数据读写。
// 表结构见 SqliteSchemaMigrations.AdventureGroup.cs（版本 35）。
public sealed partial class SqliteStateStore : ILocalAdventureGroupStore
{
    public async Task<LocalAdventureGroupState> ReadAdventureGroupAsync(string account,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            var state=await ReadOrCreateAdventureAsync(db,transaction,account,token);
            token.ThrowIfCancellationRequested();transaction.Commit();return state;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureGroup",error);}
    }

    public async Task<LocalAdventureGroupState> RenameAsync(string account,string groupName,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(groupName))throw new InvalidDataException("Adventure group name is empty");
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            using var update=db.CreateCommand();update.Transaction=transaction;
            update.CommandText="UPDATE local_adventure_accounts SET group_name=$n,revision=revision+1 WHERE account=$a";
            update.Parameters.AddWithValue("$n",groupName);update.Parameters.AddWithValue("$a",account);
            await update.ExecuteNonQueryAsync(token);
            var state=await ReadOrCreateAdventureAsync(db,transaction,account,token);
            token.ThrowIfCancellationRequested();transaction.Commit();return state;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureGroupRename",error);}
    }

    public async Task<bool> IsGroupNameAvailableAsync(string account,string groupName,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(groupName))return false;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var command=db.CreateCommand();
            command.CommandText="SELECT 1 FROM local_adventure_accounts WHERE group_name=$n COLLATE NOCASE AND account<>$a LIMIT 1";
            command.Parameters.AddWithValue("$n",groupName);command.Parameters.AddWithValue("$a",account);
            return await command.ExecuteScalarAsync(token) is null;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureGroupNameCheck",error);}
    }

    // 经验累加：规则来自 Client100AdventureEarningPolicy（满级角色 0.3 倍折算成胶囊）。
    // 等级表由 AdventureLevelTable 提供（来自 PVF adventurersystem2018.etc）。
    public async Task<LocalAdventureGroupState> AddExperienceAsync(string account,ulong gain,bool maxLevelCharacter,IAdventure2018Catalog catalog,IAdventureShopCatalog? shop,CancellationToken token)
    {
        if(gain==0)return await ReadAdventureGroupAsync(account,token);
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            var state=await ReadOrCreateAdventureAsync(db,transaction,account,token);
            // 旧服对 0.3 使用整数分解，避免浮点舍入改变每级门槛与点数余数。
            if(catalog.ExperienceRate!=0.3f)throw new InvalidDataException("Unsupported adventure experience rate");
            ulong experience=maxLevelCharacter?gain/10*3+(gain%10*3)/10:gain;
            ulong capsule=maxLevelCharacter?gain:0;
            long charge=state.CapsuleCharge;
            // [capsule max exp] 是单颗充能上限，总库存还要乘 [capsule max count]。
            long maxCharge=shop is null?0L:(long)Math.Min(
                shop.Capsules.MaximumExperience*shop.Capsules.MaximumCount,(ulong)long.MaxValue);
            ulong toCapsule=Math.Min(capsule,(ulong)Math.Max(0,maxCharge-charge));
            byte level=state.Level;
            ulong current=state.LevelExperience;
            ulong left=experience;
            while(level<catalog.MaximumLevel && left>0)
            {
                // 升级差量 = 下一级累计阈值 - 当前已累计经验（源码 num8 = A(catalog,level) - num6）
                ulong threshold=catalog.ThresholdAfter(level);
                if(threshold==0)break;   // PVF 缺该级阈值：停止升级，不能盲跳
                ulong need=threshold>current?threshold-current:0;
                if(need==0){level++;current=0;continue;}
                if(left<need){current+=left;left=0;}
                else{left-=need;level++;current=0;}
            }
            if(level>=catalog.MaximumLevel){level=catalog.MaximumLevel;current=0;}
            // 点数产出：累计经验每 [exp to get shop point] 换 1 点，按 [max shop point] 封顶（商店 0）。
            ulong pointPool=state.PointExperience+gain;
            uint expPerPoint=shop is {Shops.Length:>0}?shop.Shops[0].ExperiencePerPoint:0;
            uint maxPoint=shop is {Shops.Length:>0}?shop.Shops[0].MaximumPoint:0;
            long gained=0;
            if(expPerPoint>0)
            {
                gained=(long)(pointPool/expPerPoint);
                pointPool%=expPerPoint;
                long current0=state.Points.Length>0?state.Points[0]:0;
                if(gained>0 && current0+gained>maxPoint)gained=Math.Max(0,maxPoint-current0);
                if(gained<0)gained=0;
            }
            using var update=db.CreateCommand();update.Transaction=transaction;
            update.CommandText="""
                UPDATE local_adventure_accounts
                SET level=$l,level_experience=$e,capsule_charge=$c,capsule_period=$p,
                    point_experience=$pe,revision=revision+1
                WHERE account=$a
                """;
            update.Parameters.AddWithValue("$l",(int)level);
            update.Parameters.AddWithValue("$e",(long)current);
            update.Parameters.AddWithValue("$c",charge+(long)toCapsule);
            update.Parameters.AddWithValue("$p",CurrentPeriod());
            update.Parameters.AddWithValue("$pe",(long)pointPool);
            update.Parameters.AddWithValue("$a",account);
            await update.ExecuteNonQueryAsync(token);
            if(gained>0)
            {
                using var points=db.CreateCommand();points.Transaction=transaction;
                points.CommandText="UPDATE local_adventure_points SET points0=points0+$g,revision=revision+1 WHERE account=$a";
                points.Parameters.AddWithValue("$g",gained);
                points.Parameters.AddWithValue("$a",account);
                await points.ExecuteNonQueryAsync(token);
            }
            var next=await ReadOrCreateAdventureAsync(db,transaction,account,token);
            token.ThrowIfCancellationRequested();transaction.Commit();return next;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureGroupEarn",error);}
    }

    private static int CurrentPeriod()
    {
        // 旧服月份桶来自 DailyResetService.TodayId：UTC+2 的日期，不是 UTC+8。
        var now=DateTime.UtcNow.AddHours(2);
        return now.Year*100+now.Month;
    }

    private static async Task<LocalAdventureGroupState> ReadOrCreateAdventureAsync(
        SqliteConnection db,SqliteTransaction transaction,string account,CancellationToken token)
    {
        string? name=null,created=null;
        int level=1,period=CurrentPeriod();
        long exp=0,capsule=0,revision=0;
        ulong pointExperience=0;
        ushort challengeCategory=0;
        bool found=false;
        using(var read=db.CreateCommand())
        {
            read.Transaction=transaction;
            read.CommandText="""
                SELECT group_name,created_at_utc,level,level_experience,capsule_charge,capsule_period,revision,point_experience,challenge_category
                FROM local_adventure_accounts WHERE account=$a
                """;
            read.Parameters.AddWithValue("$a",account);
            using var rows=await read.ExecuteReaderAsync(token);
            if(await rows.ReadAsync(token))
            {
                found=true;
                name=rows.IsDBNull(0)?null:rows.GetString(0);
                created=rows.IsDBNull(1)?null:rows.GetString(1);
                level=rows.GetInt32(2);exp=rows.GetInt64(3);capsule=rows.GetInt64(4);
                period=rows.GetInt32(5);revision=rows.GetInt64(6);
                pointExperience=rows.IsDBNull(7)?0:(ulong)rows.GetInt64(7);
                challengeCategory=(ushort)rows.GetInt32(8);
            }
        }
        if(!found)
        {
            // 账号必须先存在（外键约束）；不存在就只返回默认值，不建行。
            using(var check=db.CreateCommand())
            {
                check.Transaction=transaction;check.CommandText="SELECT 1 FROM local_entry_accounts WHERE account=$a";
                check.Parameters.AddWithValue("$a",account);
                if(await check.ExecuteScalarAsync(token) is null)return LocalAdventureGroupState.Empty(account);
            }
            created=DateTimeOffset.UtcNow.ToString("O");
            var defaultName=account.Length>16?account[..16]:account;
            using var insert=db.CreateCommand();insert.Transaction=transaction;
            insert.CommandText="""
                INSERT OR IGNORE INTO local_adventure_accounts(account,group_name,created_at_utc,level,level_experience,capsule_charge,capsule_period,revision)
                VALUES($a,$n,$c,1,0,0,$p,0)
                """;
            insert.Parameters.AddWithValue("$a",account);
            insert.Parameters.AddWithValue("$n",defaultName);
            insert.Parameters.AddWithValue("$c",created);
            insert.Parameters.AddWithValue("$p",period);
            await insert.ExecuteNonQueryAsync(token);
            // 并发下可能已有别的请求建过行，重新读一次真实值
            using(var reread=db.CreateCommand())
            {
                reread.Transaction=transaction;
                reread.CommandText="SELECT group_name,created_at_utc,level,level_experience,capsule_charge,capsule_period,revision,point_experience,challenge_category FROM local_adventure_accounts WHERE account=$a";
                reread.Parameters.AddWithValue("$a",account);
                using var rows=await reread.ExecuteReaderAsync(token);
                if(await rows.ReadAsync(token))
                {
                    name=rows.IsDBNull(0)?defaultName:rows.GetString(0);
                    created=rows.IsDBNull(1)?created:rows.GetString(1);
                    level=rows.GetInt32(2);exp=rows.GetInt64(3);capsule=rows.GetInt64(4);
                    period=rows.GetInt32(5);revision=rows.GetInt64(6);
                    pointExperience=rows.IsDBNull(7)?0:(ulong)rows.GetInt64(7);
                    challengeCategory=(ushort)rows.GetInt32(8);
                }
                else name=defaultName;
            }

            using var points=db.CreateCommand();points.Transaction=transaction;
            points.CommandText="INSERT OR IGNORE INTO local_adventure_points(account,month_bucket) VALUES($a,$m)";
            points.Parameters.AddWithValue("$a",account);points.Parameters.AddWithValue("$m",period);
            await points.ExecuteNonQueryAsync(token);
        }
        int currentPeriod=CurrentPeriod();
        using(var ensurePoints=db.CreateCommand())
        {
            ensurePoints.Transaction=transaction;
            ensurePoints.CommandText="INSERT OR IGNORE INTO local_adventure_points(account,month_bucket) VALUES($a,$m)";
            ensurePoints.Parameters.AddWithValue("$a",account);ensurePoints.Parameters.AddWithValue("$m",currentPeriod);
            await ensurePoints.ExecuteNonQueryAsync(token);
        }
        using(var reset=db.CreateCommand())
        {
            reset.Transaction=transaction;
            reset.CommandText="UPDATE local_adventure_points SET points1=0,month_bucket=$m,revision=revision+1 WHERE account=$a AND month_bucket<>$m";
            reset.Parameters.AddWithValue("$a",account);reset.Parameters.AddWithValue("$m",currentPeriod);
            await reset.ExecuteNonQueryAsync(token);
        }
        var builder=ImmutableArray.CreateBuilder<long>(5);
        using(var read=db.CreateCommand())
        {
            read.Transaction=transaction;
            read.CommandText="SELECT points0,points1,points2,points3,points4 FROM local_adventure_points WHERE account=$a";
            read.Parameters.AddWithValue("$a",account);
            using var rows=await read.ExecuteReaderAsync(token);
            if(await rows.ReadAsync(token))
                for(int i=0;i<5;i++)builder.Add(rows.GetInt64(i));
            else
                for(int i=0;i<5;i++)builder.Add(0L);
        }
        var purchases=ImmutableArray.CreateBuilder<LocalAdventurePurchaseCount>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=transaction;
            read.CommandText="SELECT shop_id,item_id,purchased_count FROM local_adventure_purchases WHERE account=$a AND month_bucket=$m AND purchased_count>0 ORDER BY shop_id,item_id";
            read.Parameters.AddWithValue("$a",account);read.Parameters.AddWithValue("$m",currentPeriod);
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
                purchases.Add(new((byte)rows.GetInt32(0),(uint)rows.GetInt64(1),(ulong)rows.GetInt64(2)>uint.MaxValue?uint.MaxValue:(uint)rows.GetInt64(2)));
        }
        var representatives=ImmutableArray.CreateBuilder<LocalAdventureRepresentative>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=transaction;
            read.CommandText="SELECT group_tag,job,packed_grow,character_id FROM local_adventure_representatives WHERE account=$a ORDER BY job,packed_grow";
            read.Parameters.AddWithValue("$a",account);
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
                representatives.Add(new((byte)rows.GetInt32(0),(byte)rows.GetInt32(1),(byte)rows.GetInt32(2),(uint)rows.GetInt64(3)));
        }
        var collection=ImmutableArray.CreateBuilder<LocalAdventureCollectionItem>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=transaction;
            read.CommandText="SELECT box_index,slot_index,item_json FROM local_adventure_collection_items WHERE account=$a ORDER BY box_index,slot_index";
            read.Parameters.AddWithValue("$a",account);
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                var item=JsonSerializer.Deserialize<LocalItemAsset>(rows.GetString(2))
                    ??throw new InvalidDataException("Adventure collection item is empty");
                collection.Add(new((byte)rows.GetInt32(0),(ushort)rows.GetInt32(1),item));
            }
        }
        // 注意：无初始容量的 Builder 在 Add 后 Count != Capacity，
        // MoveToImmutable() 会抛 InvalidOperationException，必须用 ToImmutable()。
        return new LocalAdventureGroupState(account,name,created,(byte)level,(ulong)exp,capsule,period,revision,builder.ToImmutable(),pointExperience)
        {
            Purchases=purchases.ToImmutable(),Representatives=representatives.ToImmutable(),
            CollectionItems=collection.ToImmutable(),ChallengeCategory=challengeCategory
        };
    }

    public async Task<bool> TryPurchaseAsync(string account,byte shop,uint itemId,uint count,uint limit,uint amount,CancellationToken token)
    {
        if(shop>4 || itemId==0 || itemId>int.MaxValue || count==0)return false;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            int bucket=CurrentPeriod();
            using(var prior=db.CreateCommand())
            {
                prior.Transaction=transaction;
                prior.CommandText="SELECT purchased_count FROM local_adventure_purchases WHERE account=$a AND shop_id=$s AND item_id=$i AND month_bucket=$m";
                prior.Parameters.AddWithValue("$a",account);prior.Parameters.AddWithValue("$s",shop);
                prior.Parameters.AddWithValue("$i",itemId);prior.Parameters.AddWithValue("$m",bucket);
                object? value=await prior.ExecuteScalarAsync(token);
                ulong previous=value is null || value is DBNull?0UL:(ulong)Convert.ToInt64(value!);
                // limit==0 表示该商品没有购买次数上限，不能当成"上限 0 次"直接拒绝。
                if(limit>0 && previous+count>limit){transaction.Rollback();return false;}
            }
            using var purchase=db.CreateCommand();purchase.Transaction=transaction;
            purchase.CommandText="""
                INSERT INTO local_adventure_purchases(account,shop_id,item_id,month_bucket,purchased_count)
                VALUES($a,$s,$i,$m,$n)
                ON CONFLICT(account,shop_id,item_id,month_bucket) DO UPDATE SET
                    purchased_count=purchased_count+$n
                """;
            purchase.Parameters.AddWithValue("$a",account);purchase.Parameters.AddWithValue("$s",shop);
            purchase.Parameters.AddWithValue("$i",itemId);purchase.Parameters.AddWithValue("$m",bucket);
            purchase.Parameters.AddWithValue("$n",count);
            await purchase.ExecuteNonQueryAsync(token);
            using var spend=db.CreateCommand();spend.Transaction=transaction;
            // 冒险硬币商店(shop3)的余额在 points0（界面第一个），不是 points3。
            string column="points"+(shop==3?0:shop);
            spend.CommandText=$"UPDATE local_adventure_points SET {column}={column}-$n,revision=revision+1 WHERE account=$a AND {column}>=$n";
            spend.Parameters.AddWithValue("$n",amount);spend.Parameters.AddWithValue("$a",account);
            if(await spend.ExecuteNonQueryAsync(token)==0){transaction.Rollback();return false;}
            transaction.Commit();return true;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureShopPurchase",error);}
    }

    public async Task RefundPurchaseAsync(string account,byte shop,uint itemId,uint count,uint amount,CancellationToken token)
    {
        if(shop>4 || count==0)return;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            using var purchase=db.CreateCommand();purchase.Transaction=transaction;
            purchase.CommandText="""
                UPDATE local_adventure_purchases SET purchased_count=purchased_count-$n
                WHERE account=$a AND shop_id=$s AND item_id=$i AND month_bucket=$m AND purchased_count>=$n
                """;
            purchase.Parameters.AddWithValue("$a",account);purchase.Parameters.AddWithValue("$s",shop);
            purchase.Parameters.AddWithValue("$i",itemId);purchase.Parameters.AddWithValue("$m",CurrentPeriod());
            purchase.Parameters.AddWithValue("$n",count);
            if(await purchase.ExecuteNonQueryAsync(token)==0)throw new InvalidDataException("Adventure purchase refund count mismatch");
            string column="points"+shop;
            using var points=db.CreateCommand();points.Transaction=transaction;
            points.CommandText=$"UPDATE local_adventure_points SET {column}={column}+$n,revision=revision+1 WHERE account=$a";
            points.Parameters.AddWithValue("$n",amount);points.Parameters.AddWithValue("$a",account);
            await points.ExecuteNonQueryAsync(token);transaction.Commit();
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureShopPurchaseRefund",error);}
    }

    public async Task AddCapsuleChargeAsync(string account,long amount,CancellationToken token,long maximum=long.MaxValue)
    {
        if(amount<=0)return;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="UPDATE local_adventure_accounts SET capsule_charge=MIN(capsule_charge+$n,$max),revision=revision+1 WHERE account=$a";
            command.Parameters.AddWithValue("$n",amount);command.Parameters.AddWithValue("$a",account);command.Parameters.AddWithValue("$max",maximum);
            await command.ExecuteNonQueryAsync(token);transaction.Commit();
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureCapsuleRefund",error);}
    }

    public async Task<LocalAdventureGroupState> RegisterRepresentativeAsync(string account,LocalAdventureRepresentative representative,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            // 同一角色转职后重新注册时，先移走它旧的收集键，避免 (account,character_id) 唯一约束挡住。
            using(var removeOld=db.CreateCommand())
            {
                removeOld.Transaction=transaction;
                removeOld.CommandText="""
                    DELETE FROM local_adventure_representatives
                    WHERE account=$a AND character_id=$c AND NOT(job=$j AND packed_grow=$r)
                    """;
                removeOld.Parameters.AddWithValue("$a",account);
                removeOld.Parameters.AddWithValue("$j",representative.Job);
                removeOld.Parameters.AddWithValue("$r",representative.PackedGrow);
                removeOld.Parameters.AddWithValue("$c",representative.CharacterId);
                await removeOld.ExecuteNonQueryAsync(token);
            }
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                INSERT INTO local_adventure_representatives(account,group_tag,job,packed_grow,character_id,revision)
                VALUES($a,$g,$j,$r,$c,1)
                ON CONFLICT(account,job,packed_grow) DO UPDATE SET group_tag=$g,character_id=$c,revision=revision+1
                """;
            command.Parameters.AddWithValue("$a",account);command.Parameters.AddWithValue("$g",representative.GroupTag);
            command.Parameters.AddWithValue("$j",representative.Job);command.Parameters.AddWithValue("$r",representative.PackedGrow);
            command.Parameters.AddWithValue("$c",representative.CharacterId);await command.ExecuteNonQueryAsync(token);
            var state=await ReadOrCreateAdventureAsync(db,transaction,account,token);transaction.Commit();return state;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureRepresentative",error);}
    }

    public async Task<LocalAdventureGroupState> SelectChallengeAsync(string account,ushort category,CancellationToken token)
    {
        if(category==0)throw new InvalidDataException("Adventure challenge category is zero");
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="UPDATE local_adventure_accounts SET challenge_category=$c,revision=revision+1 WHERE account=$a";
            command.Parameters.AddWithValue("$c",category);command.Parameters.AddWithValue("$a",account);
            await command.ExecuteNonQueryAsync(token);
            var state=await ReadOrCreateAdventureAsync(db,transaction,account,token);transaction.Commit();return state;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureChallengeSelect",error);}
    }

    public async Task SaveCollectionItemAsync(string account,LocalAdventureCollectionItem item,CancellationToken token)
    {
        if(item.Box==0 || item.Item.Template.TemplateId==0 || item.Item.Template.TemplateId>int.MaxValue)
            throw new InvalidDataException("Invalid adventure collection item");
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                INSERT INTO local_adventure_collection_items(account,box_index,slot_index,item_id,item_json)
                VALUES($a,$b,$s,$i,$j)
                ON CONFLICT(account,box_index,slot_index) DO UPDATE SET item_id=$i,item_json=$j
                """;
            command.Parameters.AddWithValue("$a",account);command.Parameters.AddWithValue("$b",item.Box);
            command.Parameters.AddWithValue("$s",item.Slot);command.Parameters.AddWithValue("$i",item.Item.Template.TemplateId);
            command.Parameters.AddWithValue("$j",JsonSerializer.Serialize(item.Item with {Count=1}));
            await command.ExecuteNonQueryAsync(token);transaction.Commit();
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureCollectionPlace",error);}
    }

    public async Task RemoveCollectionItemAsync(string account,byte box,uint itemId,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="DELETE FROM local_adventure_collection_items WHERE account=$a AND box_index=$b AND item_id=$i";
            command.Parameters.AddWithValue("$a",account);command.Parameters.AddWithValue("$b",box);
            command.Parameters.AddWithValue("$i",itemId);await command.ExecuteNonQueryAsync(token);transaction.Commit();
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureCollectionTake",error);}
    }

    public async Task<bool> SpendPointsAsync(string account,byte shop,uint amount,CancellationToken token)
    {
        if(amount==0)return true;
        if(shop>4)return false;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            // 列名由 shop(0..4) 决定，已校验范围，不存在注入面
            string column="points"+shop;
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText=$"UPDATE local_adventure_points SET {column}={column}-$n,revision=revision+1 WHERE account=$a AND {column}>=$n";
            command.Parameters.AddWithValue("$n",(long)amount);
            command.Parameters.AddWithValue("$a",account);
            int affected=await command.ExecuteNonQueryAsync(token);
            if(affected==0){transaction.Rollback();return false;}
            transaction.Commit();return true;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureShopSpend",error);}
    }

    // 商店购买写入：先原子扣点并计入本月购买次数，再准备物品变更。
    // 物品写入失败时把点数和次数退回去，避免玩家花钱不到货。
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAdventurePurchaseAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalAdventureShopDebit? debit,CancellationToken token)
    {
        if(debit is null)
            return await PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token);
        if(!await TryPurchaseAsync(account.Account,debit.Shop,debit.ItemId,debit.Count,debit.Limit,debit.Amount,token))
            throw new LocalAdventurePurchaseRejected(19,"adventure shop points or purchase limit");
        try
        {
            return await PrepareGameplayChangeCore(account,before,account.Selected!,next,null,token);
        }
        catch
        {
            await RefundPurchaseAsync(account.Account,debit.Shop,debit.ItemId,debit.Count,debit.Amount,token);
            throw;
        }
    }

    public async Task<bool> SpendCapsuleChargeAsync(string account,long amount,CancellationToken token)
    {
        if(amount<=0)return false;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="UPDATE local_adventure_accounts SET capsule_charge=capsule_charge-$n,revision=revision+1 WHERE account=$a AND capsule_charge>=$n";
            command.Parameters.AddWithValue("$n",amount);
            command.Parameters.AddWithValue("$a",account);
            int affected=await command.ExecuteNonQueryAsync(token);
            if(affected==0){transaction.Rollback();return false;}
            transaction.Commit();return true;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureCapsuleSpend",error);}
    }

    public async Task AddPointsAsync(string account,byte shop,uint amount,CancellationToken token)
    {
        if(amount==0 || shop>4)return;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var transaction=db.BeginTransaction(deferred:false);
            await ReadOrCreateAdventureAsync(db,transaction,account,token);
            string column="points"+shop;
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText=$"UPDATE local_adventure_points SET {column}={column}+$n,revision=revision+1 WHERE account=$a";
            command.Parameters.AddWithValue("$n",(long)amount);
            command.Parameters.AddWithValue("$a",account);
            await command.ExecuteNonQueryAsync(token);
            transaction.Commit();
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AdventureShopRefund",error);}
    }
}