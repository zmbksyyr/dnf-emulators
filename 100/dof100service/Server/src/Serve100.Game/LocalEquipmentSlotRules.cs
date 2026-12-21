namespace Serve100.Game;

public static class LocalEquipmentSlotRules
{
    public static bool IsTerminal(uint id)=>id is 649 or 650 or 2636;

    // Single-player unlocks use the minimum levels of PVF quests 649, 650 and
    // 2636. Preserve explicit unlocks without completing or charging for quests.
    public static byte UnlockMask(LocalCharacter character)
        =>UnlockMask(character.Level,character.Gameplay.Quests,character.NativeEquipmentSlotMask);

    public static byte UnlockMask(int level,LocalQuestState quests,int nativeMask)
    {
        int mask=UnlockMask(quests)|(nativeMask&0x13);
        if(level>=60)mask|=0x01;
        if(level>=65)mask|=0x02;
        if(level>=90)mask|=0x10;
        return (byte)mask;
    }

    public static bool CanWear(LocalCharacter character,ushort slot)=>slot switch
    {
        22=>(UnlockMask(character)&0x01)!=0,
        23=>(UnlockMask(character)&0x02)!=0,
        25=>(UnlockMask(character)&0x10)!=0,
        _=>true
    };

    // Quest-only facts remain independent of temporary character level changes.
    public static byte UnlockMask(LocalQuestState quests)
    {
        byte mask=0;
        if(quests.Cleared.GetValueOrDefault((ushort)649)!=0)mask|=0x01;
        if(quests.Cleared.GetValueOrDefault((ushort)650)!=0)mask|=0x02;
        if(quests.Cleared.GetValueOrDefault((ushort)2636)!=0)mask|=0x10;
        return mask;
    }
}
