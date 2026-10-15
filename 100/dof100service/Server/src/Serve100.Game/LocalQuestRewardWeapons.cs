namespace Serve100.Game;

// The four skill-gated ordinary weapon rewards in companion PVF quest3198.
// Acquisition is independent of learning; only a move into a worn slot checks skills.
public static class LocalQuestRewardWeapons
{
    public static bool IsKnown(uint template)=>template is 101040193 or 102030225 or 106040148 or 109040035;
    public static bool CanEquip(uint template,LocalCharacter character)
    {
        ushort skill=template switch
        {
            101040193=>character.Job switch {0 or 9=>33,11=>95,_=>ushort.MaxValue},
            102030225=>character.Job is 1 or 7?(ushort)34:ushort.MaxValue,
            106040148=>character.Job is 3 or 8 or 10?(ushort)91:ushort.MaxValue,
            109040035=>character.Job==6?(ushort)83:ushort.MaxValue,
            _=>0
        };
        return skill==0||skill!=ushort.MaxValue&&character.Gameplay.Skills.Any(s=>s.Id==skill&&s.Level>0);
    }
}
