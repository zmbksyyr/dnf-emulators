using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class BuildMockBattle
{
    // 1.7 的礼盒正文保存在 FreshRoot，名称、图标和路径来自构建时的原物品清单。
    // 487、488 只留有材料索引和账号绑定策略，按活动材料格式重建，不添加商店价格或兑换奖励。
    static Dictionary<long,(string Path,string Body)> ReadRoad17(ZipArchive pack)
    {
        long[] ids=[490024487,490024488,490024489,490024490,490024491,490024492,490024509,490024510];
        var rows=new Dictionary<long,(string Path,string Body)>();
        Stream Open(string suffix)=>new GZipStream(pack.Entries.Single(e=>e.FullName.EndsWith(suffix,StringComparison.Ordinal)).Open(),
            CompressionMode.Decompress);
        using var names=new StreamReader(Open("/构建支持/内嵌资源/CN100.Items.gz"),new UTF8Encoding(false,true));
        using var stream=Open("/FreshRoot/gift-resources.json.gz");
        using var gifts=JsonDocument.Parse(stream);
        using var policies=Open("/FreshRoot/account-cargo-policy.json.gz");
        using var cargo=JsonDocument.Parse(policies);
        while(names.ReadLine() is {} line)
        {
            if(!line.Contains("490024",StringComparison.Ordinal))continue;
            using var doc=JsonDocument.Parse(line);
            var item=doc.RootElement;
            long id=item.GetProperty("id").GetInt64();
            if(!ids.Contains(id))continue;
            string key=id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string name=item.GetProperty("name").GetString()!;
            string path=item.GetProperty("path").GetString()!;
            if(path!=$"stackable/490024001/chn_{id}.stk"||cargo.RootElement.GetProperty(key).GetString()!="[account]")
                throw new InvalidDataException("1.7 强者物品索引或绑定策略不符 "+key);
            string body;
            if(id is 490024487 or 490024488)
            {
                var icon=item.GetProperty("icon").GetString();
                int frame=item.GetProperty("frame").GetInt32();
                body=$"""
                    [name]
                    `{name}`
                    [grade]
                    1
                    [rarity]
                    2
                    [usable job]
                    `[all]`
                    [/usable job]
                    [attach type]
                    `[account]`
                    [minimum level]
                    1
                    [icon]
                    `{icon}` {frame}
                    [icon mark]
                    `Item/IconMark.img` 34
                    [stackable type]
                    `[material]` 0
                    [move wav]
                    `IRON_TOUCH`
                    [item category]
                    `event`
                    [/item category]
                    """;
            }
            else
            {
                var source=gifts.RootElement.GetProperty(key).GetString()!.Replace("\r","");
                if(!source.Contains("`[booster]`")||!source.Contains("[booster info]")||!source.Contains("`[account]`"))
                    throw new InvalidDataException("1.7 强者礼盒脚本不符 "+key);
                body=$"[name]\n`{name}`\n"+source[source.IndexOf("[grade]",StringComparison.Ordinal)..];
                body=Regex.Replace(body,@"(?m)^\[expiration date\]\s*\x602022-01-(20|27) 06:00:00\x60[ \t]*\n","");
            }
            rows.Add(id,(path,"#PVF_File\n\n"+body.Trim()+"\n"));
        }
        if(rows.Count!=ids.Length)throw new InvalidDataException("缺少强者物品 "+string.Join(',',ids.Except(rows.Keys)));
        return rows;
    }
}
