using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private void MapInventoryRoutes(WebApplication web)
    {
        web.MapGet("/api/characters/{id:long}/inventory",(long id)=>BuildInventory(id) is { } value?JsonResult(value):NotFound());
        web.MapGet("/api/characters/{id:long}/cargo",(long id)=>BuildCargoAsync(id));
        MapCargo(web);
    }

    private async Task<IResult> BuildCargoAsync(long id)
    {
        try
        {
            var row=ReadCharacter(id);
            if(row is null)return NotFound();
            long personalCapacity=0,accountCapacity=0,accountGold=0,accountRevision=0;
            using(var connection=Open())
            {
                string prefix=LocalTablePrefix(connection);
                using(var command=connection.CreateCommand())
                {
                    command.CommandText=$"SELECT personal_capacity_100 FROM {prefix}local_entry_characters WHERE id=$id";
                    command.Parameters.AddWithValue("$id",id);
                    personalCapacity=Convert.ToInt64(command.ExecuteScalar()??0,CultureInfo.InvariantCulture);
                }
                using(var command=connection.CreateCommand())
                {
                    command.CommandText=$"SELECT cargo_capacity,cargo_gold,asset_revision FROM {prefix}local_entry_accounts WHERE account=$account";
                    command.Parameters.AddWithValue("$account",row.Account);
                    using var reader=command.ExecuteReader();
                    if(reader.Read())
                    {
                        accountCapacity=reader.GetInt64(0);
                        accountGold=reader.GetInt64(1);
                        accountRevision=reader.GetInt64(2);
                    }
                }
            }
            var names=await NamesAsync();
            var items=new List<object>();
            using(var connection=Open())
            {
                string prefix=LocalTablePrefix(connection);
                using(var command=connection.CreateCommand())
                {
                    command.CommandText=$"""
                        SELECT template_json,count,location,slot,attributes_json FROM {prefix}local_item_assets
                        WHERE (location=2 AND character_id=$id) OR (location=12 AND account=$account)
                        ORDER BY location,slot,rowid
                        """;
                    command.Parameters.AddWithValue("$id",id);
                    command.Parameters.AddWithValue("$account",row.Account);
                    using var reader=command.ExecuteReader();
                    while(reader.Read())
                    {
                        long templateId=0;
                        try
                        {
                            using var document=JsonDocument.Parse(reader.GetString(0));
                            templateId=Number(document.RootElement,"TemplateId");
                        }
                        catch(JsonException) { continue; }
                        if(templateId<=0)continue;
                        int space=reader.GetInt32(2);
                        items.Add(new
                        {
                            itemId=templateId,name=names.GetValueOrDefault(templateId,""),space,slot=reader.GetInt32(3),
                            count=reader.GetInt64(1),growth=ItemGrowth(reader.GetString(4))
                        });
                    }
                }
                using(var command=connection.CreateCommand())
                {
                    command.CommandText=$"""
                        SELECT template_id,location,slot,attributes_json FROM {prefix}local_weapon_assets
                        WHERE (location=2 AND character_id=$id) OR (location=12 AND account=$account)
                        ORDER BY location,slot,rowid
                        """;
                    command.Parameters.AddWithValue("$id",id);
                    command.Parameters.AddWithValue("$account",row.Account);
                    using var reader=command.ExecuteReader();
                    while(reader.Read())
                    {
                        long templateId=reader.GetInt64(0);
                        if(templateId<=0)continue;
                        items.Add(new
                        {
                            itemId=templateId,name=names.GetValueOrDefault(templateId,""),space=reader.GetInt32(1),
                            slot=reader.GetInt32(2),count=1L,growth=ItemGrowth(reader.GetString(3))
                        });
                    }
                }
            }
            return JsonResult(new
            {
                created=accountCapacity>0,editable=true,items,
                firstCapacity=personalCapacity,accountCapacity,maximumCapacity=CargoMaximum(),accountGold,
                characterGold=row.Gold,revision=accountRevision.ToString(CultureInfo.InvariantCulture),
                characterRevision=row.Revision.ToString(CultureInfo.InvariantCulture)
            });
        }
        catch(Exception error) when(error is IOException or InvalidDataException or JsonException or OverflowException)
        {
            log.LogWarning(error,"GmWebCargoReadFailed {Character}",id);
            return Error("仓库信息暂不可用："+error.Message,503);
        }
    }

    private object? BuildInventory(long id)
    {
        var row=ReadCharacter(id);
        if(row is null)return null;
        if(NativeEditing)return NativeInventory(row);
        string revision=row.Revision.ToString(CultureInfo.InvariantCulture);
        var result=new List<object>
        {
            new {itemId=0L,name="金币",listType=0,slot=0L,count=row.Gold,category="金币",quality=0,durability=0,
                instance="",revision,equipment=false,deletable=false}
        };
        using var connection=Open();
        string prefix=LocalTablePrefix(connection);
        using(var command=connection.CreateCommand())
        {
            command.CommandText=$"""
                SELECT instance_id,template_json,count,location,slot,attributes_json FROM {prefix}local_item_assets
                WHERE character_id=$id OR (account=$account AND character_id IS NULL)
                ORDER BY location,slot,rowid
                """;
            command.Parameters.AddWithValue("$id",id);
            command.Parameters.AddWithValue("$account",row.Account);
            using var reader=command.ExecuteReader();
            while(reader.Read())
            {
                string template=reader.GetString(1);
                int kind=1;
                long firstBagSlot=0;
                long templateId=0;
                try
                {
                    using var document=JsonDocument.Parse(template);
                    templateId=Number(document.RootElement,"TemplateId");
                    kind=checked((int)Number(document.RootElement,"Kind",1));
                    firstBagSlot=Number(document.RootElement,"FirstBagSlot");
                }
                catch(JsonException) { continue; }
                if(templateId<=0)continue;
                int location=reader.GetInt32(3);
                bool worn=location==3;
                result.Add(new
                {
                    itemId=templateId,name="",listType=location,slot=reader.GetInt32(4),count=reader.GetInt64(2),
                    category=Category(location,kind,firstBagSlot),firstBagSlot,quality=0,durability=Durability(reader.GetString(5)),instance=reader.GetString(0),
                    revision,equipment=worn&&kind!=2,deletable=false
                });
            }
        }
        using(var command=connection.CreateCommand())
        {
            command.CommandText=$"""
                SELECT instance_id,template_id,durability,location,slot FROM {prefix}local_weapon_assets
                WHERE character_id=$id OR (account=$account AND character_id IS NULL)
                ORDER BY location,slot,rowid
                """;
            command.Parameters.AddWithValue("$id",id);
            command.Parameters.AddWithValue("$account",row.Account);
            using var reader=command.ExecuteReader();
            while(reader.Read())
            {
                int location=reader.GetInt32(3);
                bool worn=location==3;
                result.Add(new
                {
                    itemId=reader.GetInt64(1),name="",listType=location,slot=reader.GetInt32(4),count=1L,
                    category=Category(location,0),quality=0,durability=reader.GetInt32(2),instance=reader.GetString(0),
                    revision,equipment=worn,deletable=false
                });
            }
        }
        using(var command=connection.CreateCommand())
        {
            command.CommandText=$"""
                SELECT instance_id,template_json,count,slot FROM {prefix}local_shared_material_assets WHERE account=$account ORDER BY slot
                """;
            command.Parameters.AddWithValue("$account",row.Account);
            using var reader=command.ExecuteReader();
            while(reader.Read())
            {
                long templateId=0;
                try
                {
                    using var document=JsonDocument.Parse(reader.GetString(1));
                    templateId=Number(document.RootElement,"TemplateId");
                }
                catch(JsonException) { continue; }
                if(templateId<=0)continue;
                result.Add(new
                {
                    itemId=templateId,name="",listType=0,slot=reader.GetInt32(3),count=reader.GetInt64(2),category="材料",quality=0,
                    durability=0,instance=reader.GetString(0),revision,equipment=false,deletable=false
                });
            }
        }
        return result.ToArray();
    }

    // Kind=Stackable 只说明可堆叠。使用与游戏背包整理相同的模板起始格，
    // 不能用快捷栏、个人仓库或金库内的格号推断物品类型。
    internal static string Category(int location,int kind,long firstBagSlot=0)
        =>location switch
        {
            1=>"时装",3=>"穿戴",7=>"宠物",38=>"勋章栏",44=>"活动收藏",45=>"账号共用",46=>"护石",
            _ when kind is (int)LocalItemKind.Weapon or (int)LocalItemKind.Equipment=>"装备",
            _=>firstBagSlot switch
            {
                65=>"消耗品",121=>"材料",177=>"任务",233=>"副职业材料",289=>"徽章",_=>"其他"
            }
        };
    private static int Durability(string attributes)
    {
        try
        {
            using var document=JsonDocument.Parse(attributes);
            return checked((int)Number(document.RootElement,"Durability"));
        }
        catch(JsonException) { return 0; }
    }
}
