using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record SkillPageRecord(LearnedSkillRecord[] Skills, byte[] Enhancement, byte[] Evolution, uint Points, Dictionary<ushort, byte[]>? Commands = null, byte[]? Preset = null, Dictionary<ushort, ushort[]>? Combos = null);
