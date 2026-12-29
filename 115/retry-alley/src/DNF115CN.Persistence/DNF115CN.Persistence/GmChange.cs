namespace DNF115CN.Persistence;

public sealed record GmChange(byte? Growth = null, byte? Awakening = null, byte Unlock = 0, int AddSp = 0, int AddCustomization = 0, long[]? DeleteItems = null, ushort[]? CompleteQuests = null, long[]? DeleteMail = null, byte? Level = null, long? Experience = null, long? Gold = null, long? Cash = null, uint? Material = null, uint? MaterialCount = null, ushort[]? ReadyQuests = null, ushort[]? AbandonQuests = null, ushort[]? UncompleteQuests = null, BlackDiamondExtension? BlackDiamond = null, GmProfileUpdate? Profile = null);

public sealed record GmProfileUpdate(string Kind, long Number = 0, int Job = 0, long Experience = 0,
    string? Name = null, byte[]? Bytes = null, int Reservation = 0, uint Item = 0, int? MaxDurability = null);
