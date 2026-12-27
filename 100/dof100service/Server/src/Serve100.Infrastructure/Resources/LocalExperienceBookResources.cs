using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public static class LocalExperienceBookResources
{
    public static bool IsBook(uint id)=>LocalExperienceBookRules.Amount(id)!=0||LocalExperienceBookRules.IsSkillBook(id);
    internal static bool RequireMetadata(uint id,GiftResourceScript script)
    {
        if(!IsBook(id))return false;
        return true;
    }
    public static LocalExperienceItemDefinition Parse(LocalItemTemplate template,string text)
    {
        if(!RequireMetadata(template.TemplateId,new GiftResourceScript(text)))throw new InvalidDataException("Unknown native experience book");
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw new InvalidDataException("Native experience book acquisition identity changed");
        var skill=LocalExperienceBookRules.SkillAward(template.TemplateId);
        return new(template,LocalExperienceItemKind.Fixed,skill is null?LocalExperienceBookRules.Amount(template.TemplateId):0,[],
            (byte)(skill is null?99:100),0,null,[]){NativeBook=true,SkillAward=skill};
    }
}
