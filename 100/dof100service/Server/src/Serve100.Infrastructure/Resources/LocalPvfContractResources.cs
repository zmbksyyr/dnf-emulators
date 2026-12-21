using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 脚本识别「契约道具」并登记到 <see cref="LocalContractRegistry"/>。
/// 判定条件来自脚本本身：stackable type 为 etc/contract 且本地化名称含契约名。
/// 这样新增天数档位（3天/7天/15天/30天）不需要改代码。
/// </summary>
internal static class LocalPvfContractResources
{
    private static readonly Regex ContractType=new(@"^`\[(etc|contract)\]`\s+0$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);

    public static void Register(CommerceResourceTexts texts,uint template,GiftResourceScript script)
    {
        if(template==0)return;
        string type=script.Section("stackable type").Replace("\r","").Trim();
        if(!ContractType.IsMatch(type))return;
        string raw=script.Section("name").Replace("\r","").Trim();
        if(raw.Length==0)return;
        string name;
        try{name=texts.LocalizedText(raw);}
        catch(InvalidDataException){return;}
        catch(IOException){return;}
        if(LocalContractRegistry.Parse(name,out var grant))LocalContractRegistry.Register(template,grant);
    }

    /// <summary>直接扫描 stackable/cash 契约道具定义：礼包根集不含某些契约礼包时也能登记齐全。</summary>
    public static int Scan(CommerceResourceTexts texts)
    {
        int registered=LocalContractRegistry.Count;
        IReadOnlyDictionary<long,string> index;
        try{index=texts.Index("stackable");}
        catch(InvalidDataException){return 0;}
        catch(IOException){return 0;}
        foreach(var row in index.OrderBy(r=>r.Key))
        {
            if(row.Key<=0||row.Key>uint.MaxValue)continue;
            if(row.Value.IndexOf("/cash/contract_",StringComparison.OrdinalIgnoreCase)<0)continue;
            try{Register(texts,(uint)row.Key,new GiftResourceScript(texts.Text(row.Value)));}
            catch(InvalidDataException){}
            catch(IOException){}
        }
        return LocalContractRegistry.Count-registered;
    }
}
