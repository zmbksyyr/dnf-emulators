using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Acquisition of intact ordinary gift items; resource use effects are not executed here.</summary>
public static class LocalPvfGiftItemTemplates
{
    public static LocalItemTemplate Parse(uint id,bool equipment,string definition,string hash,IReadOnlyList<LocalItemRequirementToken>? tokens=null)
    {
        // Reuse every existing acquisition contract verbatim, including shared materials.
        // New gift metadata must not reinterpret already persisted ordinary templates.
        try{return LocalPvfItemTemplates.Parse(id,equipment,definition,hash,tokens);}
        catch(InvalidDataException) when(tokens is null && !LocalPvfItemTemplates.HasQualificationField(definition))
        {/* Only previously unsupported intact gift items enter the fallback; qualification failures never do. */}
        if(equipment)throw new InvalidDataException("Gift equipment requires unsupported acquisition metadata");
        var script=new GiftResourceScript(definition);
        string attach=script.Section("attach type"),tradeLimit=script.Section("trade limit");
        bool accountAfterFirstTrade=tradeLimit.Length!=0;
        if(accountAfterFirstTrade && (!Regex.IsMatch(tradeLimit,@"^1\s+`\[account\]`$")
            || attach is not ("" or "`[free]`")))
            throw new InvalidDataException("Gift acquisition trade limit requires an unsupported instance policy");
        foreach(var field in script.Fields.Where(f=>!f.Name.StartsWith('/')))
            if(Regex.IsMatch(field.Name,@"(?i)trade limit|spend trade|usable period|expiry|expiration|daily delete|weekly delete|monthly delete|create date|usable datetime|packagable|avatar|creature|artifact|socket|seal count")
                && field.Name!="expiration date" && field.Name is not ("avatar" or "creature")
                && !(field.Name=="trade limit" && accountAfterFirstTrade))
                throw new InvalidDataException("Gift acquisition requires unsupported instance metadata: "+field.Name);
        if(attach is not ("" or "`[free]`" or "`[account]`"))
            throw new InvalidDataException("Gift acquisition requires unsupported attachment or sealing state: "+attach);
        long? expiration=Expiration(script.Section("expiration date"));
        LocalItemTemplate result;
        {
            string type=script.Section("stackable type");
            var match=Regex.Match(type,@"^`\[([^\]]+)\]`\s+0$");
            if(!match.Success)throw new InvalidDataException("Gift acquisition stackable subtype is unsupported");
            string storageType=match.Groups[1].Value switch
            {
                "material"=>"material","quest"=>"quest","material expert job"=>"material expert job",
                "waste" or "etc" or "expert town potion" or "booster selection" or "booster"
                    or "usable cera package" or "cera package" or "cera booster" or "booster random"
                    or "enchant waste" or "auto enchant"=>"waste",
                _=>throw new InvalidDataException("Gift acquisition requires an unsupported special item owner")
            };
            // A minimal storage definition reuses the established number/job/container validation.
            // The original resource hash remains the identity; no resource bytes are altered.
            string plain="[minimum level]\n"+Default(script.Section("minimum level"),"1")
                +"\n[usable job]\n"+script.Section("usable job")+"\n[/usable job]\n[stackable type]\n`["
                +storageType+"]` 0\n[stack limit]\n"+Default(script.Section("stack limit"),uint.MaxValue.ToString(CultureInfo.InvariantCulture))+"\n";
            result=LocalPvfItemTemplates.Parse(id,false,plain,hash);
        }
        result=result with {PvfGiftItem=true,ResourceExpiration=expiration,AccountAfterFirstTrade=accountAfterFirstTrade};
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("Gift acquisition template is invalid");
        return result;
    }

    private static string Default(string value,string fallback)=>value.Length==0?fallback:value;
    private static long? Expiration(string value)
    {
        if(value.Length==0)return null;
        if(!Regex.IsMatch(value,@"^`\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}`$")
            || !DateTime.TryParseExact(value.Trim('`'),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
            throw new InvalidDataException("Gift absolute expiration grammar is unsupported");
        long seconds=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        if(seconds is <=0 or >int.MaxValue)throw new InvalidDataException("Gift absolute expiration is outside the native core range");
        return seconds;
    }
}

// Tags inside localized multiline backtick strings are text, not executable fields.
internal sealed class GiftResourceScript
{
    internal sealed record Field(string Name,string Value,int Start,int End);
    private readonly string _text;
    internal IReadOnlyList<Field> Fields { get; }
    internal GiftResourceScript(string text)
    {
        _text=text.Replace("\r","");var markers=new List<(string Name,int Start,int End)>();
        for(int at=0;at<_text.Length;at++)
        {
            if(_text[at]=='`')
            {
                int end=_text.IndexOf('`',at+1);if(end<0)throw new InvalidDataException("Gift resource has an unterminated string");at=end;continue;
            }
            if(_text[at]!='[' || at>0 && _text[at-1]!='\n')continue;
            int close=_text.IndexOf(']',at+1),line=_text.IndexOf('\n',at);
            if(line<0)line=_text.Length;
            if(close<0 || close>=line || !_text.AsSpan(close+1,line-close-1).Trim().IsEmpty)continue;
            markers.Add((_text[(at+1)..close],at,line<_text.Length?line+1:line));at=line-1;
        }
        var fields=new List<Field>(markers.Count);
        for(int i=0;i<markers.Count;i++)
        {
            var marker=markers[i];int end=i+1<markers.Count?markers[i+1].Start:_text.Length;
            fields.Add(new(marker.Name,_text[marker.End..end].Trim(),marker.Start,end));
        }
        Fields=fields;
    }
    internal string Section(string name)
    {
        var fields=Fields.Where(f=>f.Name==name).ToArray();
        return fields.Length switch {0=>"",1=>fields[0].Value,_=>throw new InvalidDataException("Ambiguous gift resource field: "+name)};
    }
    internal static uint[] Integers(string value,bool allowEmpty=false)
    {
        if(value.Length==0)return allowEmpty?[]:throw new InvalidDataException("Gift integer list is empty");
        if(!Regex.IsMatch(value,@"^\d+(?:\s+\d+)*$"))throw new InvalidDataException("Gift integer list grammar is unsupported");
        return value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(v=>uint.TryParse(v,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)?n:
                throw new InvalidDataException("Gift integer is outside the supported range")).ToArray();
    }
}
