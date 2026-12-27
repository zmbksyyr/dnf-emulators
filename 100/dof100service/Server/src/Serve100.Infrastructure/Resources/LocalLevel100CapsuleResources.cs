using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>直升胶囊。只读取目标等级、可用等级、冷却和是否禁止在活动场景使用。</summary>
public static class LocalLevel100CapsuleResources
{
    public static LocalLevel100CapsuleDefinition Parse(LocalItemTemplate template,string definition)
    {
        var script=new GiftResourceScript(definition);
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65
            ||!script.Tags("action type").Contains("jumping lv")||!script.Tags("increase status type").Contains("levelUpByTable")
            ||GiftResourceScript.Numbers(script.Section("increase status type")) is not [_,var last,>1 and <=LocalProgressionRules.MaximumLevel and var target,..])
            throw new InvalidDataException("Capsule has no level target");
        uint maximum=Math.Min(script.Scalar("maximum level",(uint)Math.Clamp(last,1,LocalProgressionRules.MaximumLevel)),(uint)target-1);
        return new(template,LocalLevel100CapsuleRules.NativeAction,(byte)target,script.Scalar("cool time",0,int.MaxValue),script.Places())
        {MaximumLevel=(byte)maximum,ForbidScene8=script.Tags("action usable place").Contains("dont use assult"),
            CooldownGroup=script.Has("cooltime group")?script.Scalar("cooltime group",0):null};
    }
}
