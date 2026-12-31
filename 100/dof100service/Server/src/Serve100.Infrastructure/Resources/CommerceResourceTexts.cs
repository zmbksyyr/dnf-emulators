using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Catalog preparation owns reads; the frozen gameplay catalog never opens PVF in a writer transaction.</summary>
internal sealed partial class CommerceResourceTexts
{
    private readonly PvfResourceProvider? _provider;
    private ImmutableDictionary<uint,(uint Item,uint Count)>? _independent;
    internal ImmutableDictionary<uint,(uint Item,uint Count)> IndependentDisassembly=>
        LazyInitializer.EnsureInitialized(ref _independent,()=>LocalDisassemblyRecipe.ReadIndependent(Text("etc/disjoint.etc")));
    internal (uint Item,uint Count)? IndependentReward(uint template)
    {
        if(!IndependentDisassembly.TryGetValue(template,out var reward))return null;
        if(reward.Item==0||TryResolve("equipment",reward.Item)!=null||TryResolve("stackable",reward.Item)==null)
            throw new InvalidDataException("Unsupported independent disassembly output");
        return reward;
    }
    private readonly Dictionary<string,string> _syntheticTexts=new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,IReadOnlyDictionary<long,string>> _indices=new(StringComparer.OrdinalIgnoreCase);
    public CommerceResourceTexts(PvfResourceProvider provider)=>_provider=provider;
    public CommerceResourceTexts(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
    {foreach(var row in texts)_syntheticTexts.Add(row.Key,row.Value.Replace("\r",""));foreach(var row in indices)_indices[row.Key]=row.Value;}
    // 商店存档可补全旧物品的外观，但不能激活当期客户端列表以外的制作动作。
    internal IReadOnlyDictionary<long,string> NativeStackables()=>_provider?.ReadCommerceIndex("stackable").Entries??Index("stackable");
    public IReadOnlyDictionary<long,string> Index(string category)
    {
        if(_indices.TryGetValue(category,out var rows))return rows;
        if(_provider is null)throw new InvalidDataException("Synthetic catalog index is absent: "+category);
        if(_indices.Count>=8)throw new InvalidDataException("Commerce index cache exceeds category budget");
        try
        {
            var native=_provider.ReadCommerceIndex(category).Entries;
            return _indices[category]=!Serve100.Game.ResourcePins.Strict
                &&(category.Equals("stackable",StringComparison.OrdinalIgnoreCase)||category.Equals("equipment",StringComparison.OrdinalIgnoreCase))
                ?WithArchivedShopTemplates(_provider,category,native):native;
        }
        catch(InvalidDataException ex){throw new IOException("PVF commerce index could not be loaded: "+category,ex);}
    }
    public string Resolve(string category,long id)=>TryResolve(category,id)??throw new InvalidDataException("PVF commerce template is absent");
    public IReadOnlyDictionary<long,string> OptionalIndex(string category)=>_provider is null&&!_indices.ContainsKey(category)
        ?ImmutableDictionary<long,string>.Empty:Index(category);
    public string? TryResolve(string category,long id)=>Index(category).GetValueOrDefault(id);
    /// <summary>把 PVF 文本里的本地化引用（&lt;table::key&gt;）解析成显示名；非引用原样返回。</summary>
    public string LocalizedText(string value)
    {
        if(_provider is null)return value;
        return _provider.LocalizedText(value);
    }
    public string Text(string path)
    {
        if(_provider is null)return _syntheticTexts.TryGetValue(path,out var value)?value:throw new InvalidDataException("Synthetic catalog text is absent: "+path);
        // The provider owns the shared entry cache and verifies the source on
        // every read. Catalogs only need the line endings normalized here.
        try{return _provider.ReadCommerceText(path).Replace("\r","");}
        catch(InvalidDataException ex){throw new IOException("PVF commerce text could not be loaded: "+path,ex);}
    }
    public string? OptionalText(string path)
    {
        if(_provider is null)return _syntheticTexts.GetValueOrDefault(path);
        try{return Text(path);}catch(FileNotFoundException){return null;}
        catch(IOException ex) when(ex.InnerException is FileNotFoundException){return null;}
    }
    internal T Cached<T>(string category,string key,Func<T> factory) where T:class
        =>_provider is null?factory():_provider.Cached(category,key,factory);
    public string Hash(string path)
    {
        if(_provider is null)return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Text(path))));
        try{return _provider.Probe(path).Sha256;}
        catch(InvalidDataException ex){throw new IOException("PVF commerce resource hash could not be loaded: "+path,ex);}
    }
    public IReadOnlyList<LocalItemRequirementToken> WeaponRequirementTokens(string path)
        =>_provider?.ReadWeaponRequirementTokens(path)??throw new InvalidDataException("Native weapon qualification tokens are absent");
    public static string Section(string text,string tag)
    {
        text=text.Replace("\r","");
        string header="["+tag+"]";int headerStart=-1,contentStart=-1;
        for(int at=0;at<=text.Length;)
        {
            int lineEnd=text.IndexOf('\n',at);if(lineEnd<0)lineEnd=text.Length;
            ReadOnlySpan<char> line=text.AsSpan(at,lineEnd-at).TrimEnd(" \t");
            if(line.Equals(header.AsSpan(),StringComparison.OrdinalIgnoreCase))
            {
                int start=lineEnd<text.Length?lineEnd+1:lineEnd;
                // 重复声明以最后一次为准，与客户端覆盖读取一致。
                headerStart=at;contentStart=start;
            }
            if(lineEnd>=text.Length)break;at=lineEnd+1;
        }
        return headerStart<0?"":Value(contentStart);
        string Value(int start)
        {
            for(int at=start;at<=text.Length;)
            {
                int lineEnd=text.IndexOf('\n',at);if(lineEnd<0)lineEnd=text.Length;
                if(text.AsSpan(at,lineEnd-at).TrimStart(" \t").StartsWith("[",StringComparison.Ordinal))
                    return text[start..at];
                if(lineEnd>=text.Length)break;at=lineEnd+1;
            }
            return text[start..];
        }
    }
    private static readonly ResourceReadCache<string,Regex> BlockPatterns=new(128,128,4,static _=>1);
    public static string Block(string text,string tag)
    {
        text=text.Replace("\r","");
        Regex Create()=>new(@"(?ims)^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        var pattern=tag.Length<=256?BlockPatterns.Get(tag,Create):Create();
        var matches=pattern.Matches(text);
        return matches.Count==0?Section(text,tag):matches[^1].Groups[1].Value;
    }
    public static double[] Numbers(string text)
    {
        var values=new List<double>();
        for(int at=0;at<text.Length;)
        {
            bool negative=text[at]=='-'&&at+1<text.Length&&char.IsDigit(text[at+1]);
            if(!negative&&!char.IsDigit(text[at])){at++;continue;}
            int start=at;if(negative)at++;
            while(at<text.Length&&char.IsDigit(text[at]))at++;
            if(at<text.Length&&text[at]=='.'&&at+1<text.Length&&char.IsDigit(text[at+1]))
            {
                at++;while(at<text.Length&&char.IsDigit(text[at]))at++;
            }
            string literal=text[start..at];
            if(!double.TryParse(literal,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double value))
                throw new InvalidDataException("PVF numeric declaration is invalid");
            values.Add(value);
        }
        return values.ToArray();
    }
    public static double Number(string text,string tag,double fallback=0)=>Numbers(Section(text,tag)).FirstOrDefault(fallback);
    public static uint EquipmentSaleRate(string priceTable)
    {
        var rates=Numbers(Section(priceTable,"rate"));
        if(rates.Length==0 || rates[0] is <=0 or >1000 || rates[0]!=Math.Truncate(rates[0]))
            throw new InvalidDataException("Equipment sell rate invalid");
        return (uint)rates[0];
    }
    // 分解按基础价值计算，不受装备当前耐久和卖店九折影响。
    public static uint EquipmentDisassemblyValue(double value,uint rate)
        =>(uint)Math.Max(1,checked((long)value*rate)/1000);
    // Equipment skill containers have their own [value] (for example, skill levels).
    // They are not the item's monetary value. Keep duplicate monetary fields invalid.
    public static double ItemValue(string text,double missing=-1)
    {
        var fields=new GiftResourceScript(text).Fields;
        string? value=null,price=null;bool skills=false;
        foreach(var field in fields)
        {
            if(field.Name=="all skill item container")
            {
                if(skills)throw new InvalidDataException("Nested equipment skill container");
                skills=true;continue;
            }
            if(field.Name=="/all skill item container")
            {
                if(!skills)throw new InvalidDataException("Unmatched equipment skill container");
                skills=false;continue;
            }
            if(skills)continue;
            if(field.Name is not ("value" or "price"))continue;
            ref string? target=ref (field.Name=="value"?ref value:ref price);
            if(target is not null)throw new InvalidDataException("Ambiguous commerce field: "+field.Name);
            target=field.Value;
        }
        if(skills)throw new InvalidDataException("Unterminated equipment skill container");
        if(value is null&&price is null)return missing;
        return Numbers(value??"").FirstOrDefault(Numbers(price??"").FirstOrDefault(-1));
    }
    // Sale metadata tolerates repeated and nested fields that do not describe the
    // root item value (for example monster cards keep an ability [value] inside
    // [all skill item container]). Purchase validation keeps the strict ItemValue
    // contract above.
    public static (double Value,bool Forbidden) SaleValue(string text,bool stackable)
    {
        var fields=new GiftResourceScript(text).Fields;
        string? value=null,price=null;bool skills=false,forbidden=false;
        foreach(var field in fields)
        {
            if(field.Name=="all skill item container")
            {
                if(skills)throw new InvalidDataException("Nested equipment skill container");
                skills=true;continue;
            }
            if(field.Name=="/all skill item container")
            {
                if(!skills)throw new InvalidDataException("Unmatched equipment skill container");
                skills=false;continue;
            }
            if(skills)continue;
            if(field.Name is "not for sale" or "not sell" or "cannot sell")
            {
                if(Numbers(field.Value).Any(n=>n!=0))forbidden=true;
                continue;
            }
            if(field.Name=="value"&&value is null)value=field.Value;
            else if(field.Name=="price"&&price is null)price=field.Value;
        }
        if(skills)throw new InvalidDataException("Unterminated equipment skill container");
        if(string.IsNullOrWhiteSpace(value))value=null;
        if(string.IsNullOrWhiteSpace(price))price=null;
        double raw;
        if(value is not null)raw=Numbers(value).FirstOrDefault(-1);
        else if(price is not null)raw=Numbers(price).FirstOrDefault(-1);
        else raw=stackable?0:-1;
        return(raw,forbidden);
    }
}
