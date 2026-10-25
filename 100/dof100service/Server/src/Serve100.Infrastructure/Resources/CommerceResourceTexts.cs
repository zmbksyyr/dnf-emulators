using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Catalog preparation owns reads; the frozen gameplay catalog never opens PVF in a writer transaction.</summary>
internal sealed class CommerceResourceTexts
{
    private readonly PvfResourceProvider? _provider;
    private readonly Dictionary<string,string> _syntheticTexts=new(StringComparer.OrdinalIgnoreCase);
    private readonly ResourceReadCache<string,string> _texts=new(8*1024*1024,4096,1,static text=>text.Length,2*1024*1024,StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,IReadOnlyDictionary<long,string>> _indices=new(StringComparer.OrdinalIgnoreCase);
    public CommerceResourceTexts(PvfResourceProvider provider)=>_provider=provider;
    internal ResourceReadCacheInfo TextCacheInfo=>_texts.Info;
    public CommerceResourceTexts(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
    {foreach(var row in texts)_syntheticTexts.Add(row.Key,row.Value.Replace("\r",""));foreach(var row in indices)_indices.Add(row.Key,row.Value);}
    public IReadOnlyDictionary<long,string> Index(string category)
    {
        if(_indices.TryGetValue(category,out var rows))return rows;
        if(_provider is null)throw new InvalidDataException("Synthetic catalog index is absent: "+category);
        if(_indices.Count>=8)throw new InvalidDataException("Commerce index cache exceeds category budget");
        try{return _indices[category]=_provider.ReadCommerceIndex(category).Entries;}
        catch(InvalidDataException ex){throw new IOException("PVF commerce index could not be loaded: "+category,ex);}
    }
    public string Resolve(string category,long id)=>TryResolve(category,id)??throw new InvalidDataException("PVF commerce template is absent");
    public IReadOnlyDictionary<long,string> OptionalIndex(string category)=>_provider is null&&!_indices.ContainsKey(category)
        ?ImmutableDictionary<long,string>.Empty:Index(category);
    public string? TryResolve(string category,long id)=>Index(category).GetValueOrDefault(id);
    public string Text(string path)
    {
        if(_provider is null)return _syntheticTexts.TryGetValue(path,out var value)?value:throw new InvalidDataException("Synthetic catalog text is absent: "+path);
        try{return _texts.Get(path,()=>_provider.ReadCommerceText(path).Replace("\r",""));}
        catch(InvalidDataException ex){throw new IOException("PVF commerce text could not be loaded: "+path,ex);}
    }
    public string? OptionalText(string path)
    {
        if(_provider is null)return _syntheticTexts.GetValueOrDefault(path);
        try{return Text(path);}catch(FileNotFoundException){return null;}
        catch(IOException ex) when(ex.InnerException is FileNotFoundException){return null;}
    }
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
        text=text.Replace("\r","");var matches=Regex.Matches(text,@"(?im)^\["+Regex.Escape(tag)+@"\][ \t]*\n",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(matches.Count==0)return "";
        if(matches.Count!=1)
        {
            if(tag=="attach type")return new GiftResourceScript(text).Section(tag);
            throw new InvalidDataException("Ambiguous commerce field: "+tag);
        }
        int at=matches[0].Index+matches[0].Length;var end=Regex.Match(text[at..],@"(?m)^\[",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        return end.Success?text.Substring(at,end.Index):text[at..];
    }
    public static string Block(string text,string tag)
    {
        text=text.Replace("\r","");var matches=Regex.Matches(text,@"(?ims)^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        return matches.Count switch {0=>Section(text,tag),1=>matches[0].Groups[1].Value,_=>throw new InvalidDataException("Ambiguous commerce block: "+tag)};
    }
    public static double[] Numbers(string text)=>Regex.Matches(text,@"-?\d+(?:\.\d+)?",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Select(m=>double.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
    public static double Number(string text,string tag,double fallback=0)=>Numbers(Section(text,tag)).FirstOrDefault(fallback);
    // Equipment skill containers have their own [value] (for example, skill levels).
    // They are not the item's monetary value. Keep duplicate monetary fields invalid.
    public static double ItemValue(string text)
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
        return Numbers(value??"").FirstOrDefault(Numbers(price??"").FirstOrDefault(-1));
    }
}
