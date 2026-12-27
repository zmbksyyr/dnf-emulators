using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Freezes PVF metadata at startup or on first attachment lookup for a newly prepared template.</summary>
public sealed class LocalPlayerMailPolicy : ILocalPlayerMailPolicy
{
    private readonly CommerceResourceTexts _resources;private readonly ILocalItemTemplates _templates;
    internal (string Path,string Text) AuctionDefinition(uint id)
    {
        string path=_resources.TryResolve("equipment",id)??_resources.Resolve("stackable",id);
        return (path.ToLowerInvariant().Replace('\\','/'),_resources.Text(path));
    }
    private readonly object _prepareGate=new();
    private ImmutableDictionary<byte,long> _gold=ImmutableDictionary<byte,long>.Empty;
    private ImmutableDictionary<uint,long> _weight=ImmutableDictionary<uint,long>.Empty;
    private ImmutableDictionary<uint,LocalPlayerMailAttachmentPolicy> _attachments=ImmutableDictionary<uint,LocalPlayerMailAttachmentPolicy>.Empty;
    private sealed record MailItemWeight(long Value);
    private sealed record MailItemMetadata(long Weight,string ResourceHash,LocalMailAttachmentRule Rule,bool LifetimeRestricted);
    public ImmutableHashSet<uint> Mismatched {get;private set;}=[];
    public LocalPlayerMailPolicy(PvfResourceProvider resources,ILocalItemTemplates templates)
        :this(new CommerceResourceTexts(resources),templates) { }
    private LocalPlayerMailPolicy(CommerceResourceTexts resources,ILocalItemTemplates templates)
    {_resources=resources;_templates=templates;}
    public static LocalPlayerMailPolicy Parse(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices,ILocalItemTemplates templates)
        =>new(new CommerceResourceTexts(texts,indices),templates);
    public int Prepare(IEnumerable<uint> ids)
    {
        lock(_prepareGate)return PrepareCore(ids);
    }
    private int PrepareCore(IEnumerable<uint> ids)
    {
        if(_gold.Count==0)_gold=ParseGold(_resources.Text("etc/goldlimitbylevel.etc"));
        var weights=_weight.ToBuilder();var attachments=_attachments.ToBuilder();
        foreach(uint id in ids.Distinct())
        {
            if(id==0 || weights.ContainsKey(id) && (attachments.ContainsKey(id) || _templates.Get(id) is null))continue;
            // The current PVF equipment/stackable indices bound this owner-local snapshot.
            // A fixed template quota must not reject a larger, otherwise valid drop catalog.
            string? path=_resources.TryResolve("equipment",id)??_resources.TryResolve("stackable",id);
            if(path is null)throw new InvalidDataException("Saved ordinary asset has no authoritative weight metadata");
            var template=_templates.Get(id);
            // Saved unsupported templates still get authoritative weight; they acquire no new mail/grant permission.
            if(template is null)
            {
                weights[id]=_resources.Cached("mail-weight",path,()=>new MailItemWeight(ParseWeight(_resources.Text(path)))).Value;
                continue;
            }
            var metadata=_resources.Cached("mail-attachment",path,()=>ReadItemMetadata(path));
            weights[id]=metadata.Weight;
            // 模板与资源对不上的物品只关掉它自己的邮寄，不影响其余物品。
            if(metadata.ResourceHash!=template.ResourceHash){Mismatched=Mismatched.Add(id);continue;}
            attachments[id]=new(id,metadata.ResourceHash,metadata.Rule,metadata.LifetimeRestricted);
        }
        _weight=weights.ToImmutable();_attachments=attachments.ToImmutable();return _weight.Count;
    }
    private MailItemMetadata ReadItemMetadata(string path)
    {
        string text=_resources.Text(path);
        var script=new GiftResourceScript(text);
        long weight=ParseWeight(script);
        string hash=_resources.Hash(path);
        string attach=CommerceResourceTexts.Section(text,"attach type").Trim();
        var rule=attach switch
        {
            "`[free]`"=>LocalMailAttachmentRule.Free,
            "`[account]`" or "`[account bound]`" or "`[account-bind]`"=>LocalMailAttachmentRule.Account,
            "`[sealing]`" or "`[seal]`"=>LocalMailAttachmentRule.Sealed,
            "`[trade limit]`"=>LocalMailAttachmentRule.TradeLimit,
            _=>LocalMailAttachmentRule.Unsupported
        };
        // Fresh zero-trade acquisition does not authorize a transfer that must update a finite trade counter.
        if(script.Fields.Any(field=>field.Name is "trade limit" or "trade limit max"))
            rule=LocalMailAttachmentRule.TradeLimit;
        bool timed=Regex.IsMatch(text,@"(?im)^\[(?:expiration date|usable period|period|expire time|lifetime|equipment duration|daily delete item|weekly delete item|monthly delete item)\][ \t]*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        return new(weight,hash,rule,timed);
    }
    public long GoldCarryLimit(byte level)=>_gold.TryGetValue(level,out long value)?value:throw new InvalidDataException("Asset gold limit requires a prepared actual level 0..100");
    public long ItemWeight(uint templateId)
    {
        if(_weight.TryGetValue(templateId,out long value))return value;
        // A gift/reward template acquired after startup is not in the frozen weight
        // snapshot. Its PVF row remains authoritative; weigh exactly that one template
        // on demand instead of failing the whole open. Never invent a default weight.
        lock(_prepareGate)
        {
            if(_weight.TryGetValue(templateId,out value))return value;
            // No count quota here either: the PVF index already bounds the table, and a full
            // quota rejected every item outside the startup snapshot.
            if(templateId==0)
                throw new InvalidDataException("Asset weight metadata was not prepared");
            string? path=_resources.TryResolve("equipment",templateId)??_resources.TryResolve("stackable",templateId);
            if(path is null)throw new InvalidDataException("Saved ordinary asset has no authoritative weight metadata");
            value=ParseWeight(_resources.Text(path));
            _weight=_weight.SetItem(templateId,value);
            return value;
        }
    }
    public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId)
    {
        if(_attachments.TryGetValue(templateId,out var existing))return existing;
        // A template acquired after startup may have been weighed before the ordinary
        // catalog knew it. Weight alone never authorizes a transfer. Reuse the exact
        // startup hash, attach-type, lifetime and trade-limit checks for this one ID.
        if(_gold.IsEmpty||templateId==0||_templates.Get(templateId) is null||Mismatched.Contains(templateId))return null;
        lock(_prepareGate)
        {
            if(!_attachments.ContainsKey(templateId))PrepareCore([templateId]);
            return _attachments.GetValueOrDefault(templateId);
        }
    }
    public static long ParseWeight(string text)=>ParseWeight(new GiftResourceScript(text));
    private static long ParseWeight(GiftResourceScript script)
    {
        // Native equipment052CE671 and stackable052F418B overwrite the same
        // resource+98 scalar for each weight tag, in script order.
        long weight=0;
        foreach(var field in script.Fields.Where(field=>field.Name=="weight"))
        {
            // 重量可以写成小数（欢乐代币券为 0.1），负重按整数单位计算，不足 1 的部分不计。
            if(!decimal.TryParse(field.Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal value)||value>int.MaxValue)
                throw new InvalidDataException("Ordinary item weight metadata is invalid");
            weight=(long)value;
        }
        return weight;
    }
    public static ImmutableDictionary<byte,long> ParseGold(string text)
    {
        var section=Regex.Match(text,@"\A\s*\[gold limit from level\]\s*(.*?)\[/gold limit from level\]\s*\z",RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!section.Success)throw new InvalidDataException("Missing complete authoritative gold limit table");
        string[] fields=section.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length!=202)throw new InvalidDataException("Gold limit table requires exactly level 0..100 pairs");
        var values=ImmutableDictionary.CreateBuilder<byte,long>();
        for(int level=0;level<=100;level++)
        {
            if(!int.TryParse(fields[level*2],NumberStyles.Integer,CultureInfo.InvariantCulture,out int actual) || actual!=level
                || !long.TryParse(fields[level*2+1],NumberStyles.None,CultureInfo.InvariantCulture,out long maximum)
                || maximum<0 || maximum>int.MaxValue || level>0 && maximum==0)
                throw new InvalidDataException("Authoritative gold limit level/value is invalid");
            values.Add((byte)level,maximum);
        }
        return values.ToImmutable();
    }
}
