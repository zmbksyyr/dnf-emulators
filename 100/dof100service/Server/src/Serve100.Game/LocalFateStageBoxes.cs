namespace Serve100.Game;

public static class LocalFateStageBoxes
{
    // Event 4171 reopens the five stage boosters dated 2021-11-11. The activity owner
    // stores those awards without an instance deadline. The GM gift catalog uses the
    // existing archived-gift sentinel for the same resource. Neither path renews a timer.
    private static bool Reviewed(LocalItemTemplate template)=>template.ResourceHash==(template.TemplateId switch
    {
        490023499=>"58A94E93DD1A5A485B05AAF34B217BA8B66870BDEB8972851C9B4008E7D29AC5",
        490023500=>"F2369D46FE7A1776B78F271C4B818BA983D1AE453C479E6AE69C3BDDC69942C6",
        490023501=>"96B9F0815D004392ED341AE1D792A3AC6D9D15831048B8791ABF7145AB21D08A",
        490023502=>"9AB6AF25A5F784A1D663C8B7138952CFBF99F346FAC06AFA3ABDBB671AEA714E",
        490023503=>"444F43D12B4AE2D5DE8D83BE74A5A4EB1BEBABFF94FEF373E713B52EC519A5D8",
        _=>null
    });

    public static bool ProjectDeadline(LocalItemAsset row)=>row.Template is
        {Kind:LocalItemKind.Stackable,TemplateId:>=490023499 and <=490023503,PvfGiftItem:false}
        &&row.Attributes.ExpiresAt is null&&!LocalDungeonDropRules.HasLifetime(row.Template)
        &&Reviewed(row.Template)&&LocalItemRules.OrdinaryNew(row);

    internal static bool Matches(LocalItemAsset row,LocalItemTemplate expected)
    {
        if(row.Template==expected)return true;
        if(row.Template is not {Kind:LocalItemKind.Stackable,PvfGiftItem:true,ResourceExpiration:int.MaxValue}
            ||row.Attributes.ExpiresAt!=int.MaxValue||!Reviewed(expected)||LocalDungeonDropRules.HasLifetime(expected))
            return false;
        var normalized=expected with {PvfGiftItem=true,ResourceExpiration=int.MaxValue,
            WeaponQualification=LocalWeaponQualification.None};
        return LocalItemRules.SameBoxSourceTemplate(row.Template,normalized);
    }
}
