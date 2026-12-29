using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private static IEnumerable<LocalItemAsset> CharacterItems(NativeSaveExport.Database db,long id,LocalPvfItemTemplates templates,PlayerRefresh? refresh)
    {
        return db.Read("""
            SELECT i.list,i.slot,i.template,i.data,i.durability,g.upgrade,g.forge,g.amplify_type,g.amplify_value,
                   g.enchant,g.enchant_level,g.cargo_locked,g.seal_state,d.expires_at,
                   g.change_ability,g.pending_change_ability,g.amalgamation,g.custom_ability_grades,g.guild_medal_gems,g.random_title_enchant
            FROM native_item i LEFT JOIN native_item_growth g USING(character_id,list,slot,template)
            LEFT JOIN native_item_daily d ON d.scope=0 AND d.holder=i.character_id AND d.list=i.list
                AND d.slot=i.slot AND d.template=i.template AND d.data=i.data
            WHERE i.character_id=@p0 ORDER BY i.list,i.slot
            """,r=>
            {
                int list=r.GetInt32(0),slot=r.GetInt32(1);
                if(refresh!=null)
                {
                    if(!refresh.HasSlot(false,id,list,slot))return null;
                    // The ordinary asset projection has no avatar, creature, artifact
                    // or talisman instance owner. Their native rows stay in this file,
                    // outside ordinary bag allocation. Pet consumables still project.
                    if(list is 1 or 46||list==3&&slot is >=34 and <=36||list==LocalItemRules.PetConsumableLocation
                        &&slot<LocalItemRules.FirstPetConsumableSlot)return null;
                }
                return RestoreItem(templates,r);
            },id).OfType<LocalItemAsset>();
    }

    private static IEnumerable<LocalItemAsset> AccountItems(NativeSaveExport.Database db,long owner,LocalPvfItemTemplates templates,PlayerRefresh? refresh)
    {
        var stored=db.Read("""
            SELECT 12,v.slot,v.template,v.data,v.durability,v.upgrade,v.forge,v.amplify_type,v.amplify_value,
                v.enchant,v.enchant_level,v.cargo_locked,v.seal_state,d.expires_at
            FROM native_account_vault_item v LEFT JOIN native_item_daily d ON d.scope=1 AND d.holder=v.account_id
                AND d.list=12 AND d.slot=v.slot AND d.template=v.template AND d.data=v.data WHERE v.account_id=@p0
            UNION ALL SELECT 45,a.slot,a.template,a.amount,0,0,0,0,0,0,0,0,0,d.expires_at
            FROM native_account_common_item a LEFT JOIN native_item_daily d ON d.scope=2 AND d.holder=a.account_id
                AND d.list=45 AND d.slot=a.slot AND d.template=a.template AND d.data=a.amount WHERE a.account_id=@p0
            """,r=>refresh==null||refresh.HasSlot(true,owner,r.GetInt32(0),r.GetInt32(1))
                ?RestoreItem(templates,r):null,owner);
        foreach(var item in stored.OfType<LocalItemAsset>())yield return item;
        var fixedSlots=db.Read("""
            SELECT slot,amount FROM native_crystal_warehouse WHERE account_id=@p0
            UNION ALL SELECT slot,amount FROM native_soul_warehouse WHERE account_id=@p0
            """,r=>(Slot:checked((ushort)r.GetInt32(0)),Amount:checked((uint)r.GetInt64(1))),owner);
        foreach(var entry in fixedSlots)
        {
            if(refresh!=null&&!refresh.HasSlot(true,owner,0,entry.Slot))continue;
            var template=PrepareNativeItem(templates,LocalSharedMaterialRules.Templates[entry.Slot-363]);
            yield return new(Guid.NewGuid(),template,entry.Amount,0,entry.Slot,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        }
    }

    private static LocalItemTemplate PrepareNativeItem(LocalPvfItemTemplates items,uint item)
    {
        items.PrepareGm(item);
        return items.GetGm(item)??throw new InvalidDataException($"物品 {item} 没有可用的普通物品模板，停止转换以保留原物品。");
    }

    private static LocalItemAsset RestoreItem(LocalPvfItemTemplates items,SqliteDataReader row)
    {
        long N(int i)=>row.IsDBNull(i)?0:row.GetInt64(i);
        checked
        {
            var template=PrepareNativeItem(items,(uint)N(2));
            byte location=(byte)N(0);
            ushort slot=(ushort)N(1);
            // An older native save can still have a gem in the last consumable
            // slots (112..120). Validate its source before the UID-preserving move.
            if(location==0&&LocalMedalInventory.IsGem(template))
                template=template with {FirstBagSlot=65,LastBagSlot=120};
            uint data=(uint)N(3);
            bool stack=template.Kind==LocalItemKind.Stackable;
            long? expires=row.FieldCount>13&&!row.IsDBNull(13)?N(13):null;
            if(expires is <=0 or >253402300799)throw new InvalidDataException("无法识别物品到期时间。");
            var attributes=new LocalItemAttributes(stack?0:data,(ushort)N(4),(byte)N(5),(byte)N(6),(byte)N(7),
                (ushort)N(8),(uint)N(9),(byte)N(12),ExpiresAt:expires,Locked:N(11)!=0){EnchantUpgradeCount=(byte)N(10)};
            byte[] bytes=new byte[119];
            if(!stack&&row.FieldCount==20)
            {
                if(LocalMedalInventory.IsMedal(template)&&!row.IsDBNull(18))
                    ((byte[])row[18]).CopyTo(bytes,101);
                attributes=attributes with {ChangeAbility=(uint)N(14),PendingChangeAbility=(uint)N(15),
                    Amalgamation=(uint)N(16),FusionGrades=N(16)==0?0:(ulong)N(17),RandomTitleEnchant=(uint)N(19)};
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(97),attributes.RandomTitleEnchant);
                if(N(16)==0&&LocalAmalgamation.Group(template.TemplateId)==4&&N(17) is >=1 and <=3)
                    bytes[114]=(byte)N(17);
            }
            bytes[10]=attributes.Reinforcement;bytes[13]=attributes.Binding;bytes[19]=attributes.AmplificationType;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14),attributes.Enchantment);
            bytes[18]=attributes.EnchantUpgradeCount;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20),attributes.AmplificationValue);
            // native_item_daily 保存绝对 Unix 秒。重建库存核心时沿用原期限，不按当前时间续期。
            if(expires is >0 and <=int.MaxValue)
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(56),checked((int)expires.Value));
            bytes[0x57]=attributes.Forge;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14),attributes.Enchantment);
            bytes[18]=attributes.EnchantUpgradeCount;
            return new(Guid.NewGuid(),template,stack?data:1,location,slot,attributes,bytes.ToImmutableArray(),[]);
        }
    }
}
