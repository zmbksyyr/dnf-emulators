namespace Serve100.Game;

public sealed record LocalExperienceBookCommand(ushort Sequence,ushort Slot):SessionCommand;

public enum LocalExperienceBookSkillKind { Sp,Tp }

public readonly record struct LocalSkillBookAward(LocalExperienceBookSkillKind Kind,byte Amount);

// Explicit compatibility policy for the native C30 books. The six experience
// books have no increase-status payload; their advertised fixed amounts are not
// parsed from text. The four SP/TP books are fixed by template identity too.
public static class LocalExperienceBookRules
{
    public static uint Amount(uint template)=>template switch
    {1034=>100,1035=>1000,1036=>10000,1037=>100000,1231=>1000000,1232=>10000000,_=>0};

    // The slot in C1/30 names an inventory row, not a template. The owner reads
    // the actual template from that row and grants the fixed points of the four
    // qualified skill books; every other template remains outside this rule.
    public static LocalSkillBookAward? SkillAward(uint template)=>template switch
    {
        1031=>new(LocalExperienceBookSkillKind.Sp,5),1038=>new(LocalExperienceBookSkillKind.Sp,20),
        1204=>new(LocalExperienceBookSkillKind.Tp,1),1205=>new(LocalExperienceBookSkillKind.Tp,5),_=>null
    };
    public static bool IsSkillBook(uint template)=>SkillAward(template) is not null;
    // S1/30 byte3: 0x00 is the SP category, 0x11 the TP category.
    public static byte NativeKind(LocalExperienceBookSkillKind kind)=>kind==LocalExperienceBookSkillKind.Tp?(byte)0x11:(byte)0x00;
}
