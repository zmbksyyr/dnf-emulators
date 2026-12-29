using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record SkillPageRecord(LearnedSkillRecord[] Skills, byte[] Enhancement, byte[] Evolution, uint Points, Dictionary<ushort, byte[]>? Commands = null, byte[]? Preset = null, Dictionary<ushort, ushort[]>? Combos = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<ushort, ushort[]>? ComboPresets { get; init; }

    // Native C2347 contexts are opaque, not the five-word CNCP extra-skill format.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<byte, byte[]>? NativeComboSlots { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte? NativeComboSelection { get; init; }

    public byte[]? SkillSwitches { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? EquipmentSkillSlots { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? EquipmentSkillCommands { get; init; }
}
