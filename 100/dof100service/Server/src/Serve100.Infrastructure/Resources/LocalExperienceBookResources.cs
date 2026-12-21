using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public static class LocalExperienceBookResources
{
    private static readonly ImmutableHashSet<string> Fields=ImmutableHashSet.Create(StringComparer.Ordinal,
        "name","explain","grade","attach type","rarity","weight","usable job","/usable job","minimum level",
        "stack limit","icon","field image","stackable type","price","value","move wav","use wav");
    public static bool IsBook(uint id)=>LocalExperienceBookRules.Amount(id)!=0||LocalExperienceBookRules.IsSkillBook(id);
    internal static bool RequireMetadata(uint id,GiftResourceScript script)
    {
        if(!IsBook(id))return false;
        // The SP+5 and TP books use etc subtype 8, while SP+20 uses the older
        // etc subtype 1. Keep each exact resource grammar; this does not admit
        // any other etc 8 item.
        string expectedStackable=id is 1031 or 1204 or 1205?"`[etc]` 8":"`[etc]` 1";
        if(script.Fields.Any(f=>!Fields.Contains(f.Name))||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
            ||script.Fields.Count(f=>f.Name=="usable job")!=1||script.Fields.Count(f=>f.Name=="/usable job")!=1
            ||script.Section("/usable job").Length!=0||script.Section("stackable type")!=expectedStackable)
            throw new InvalidDataException("Native experience book has unsupported or incomplete resource metadata");
        foreach(string field in new[]{"price","value"})
            if(script.Fields.Any(f=>f.Name==field)&&!uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException("Native experience book monetary metadata is invalid");
        return true;
    }
    public static LocalExperienceItemDefinition Parse(LocalItemTemplate template,string text)
    {
        if(!RequireMetadata(template.TemplateId,new GiftResourceScript(text)))throw new InvalidDataException("Unknown native experience book");
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.SameBoxSourceTemplate(template,acquired)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw new InvalidDataException("Native experience book acquisition identity changed");
        var skill=LocalExperienceBookRules.SkillAward(template.TemplateId);
        return new(template,LocalExperienceItemKind.Fixed,skill is null?LocalExperienceBookRules.Amount(template.TemplateId):0,[],
            (byte)(skill is null?99:100),0,null,[]){NativeBook=true,SkillAward=skill};
    }
}
