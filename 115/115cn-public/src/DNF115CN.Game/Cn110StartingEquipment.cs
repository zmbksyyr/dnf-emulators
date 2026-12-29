using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110StartingEquipment
{
    private static readonly ConditionalWeakTable<PvfGameContent, Cn110StartingEquipment> Cache = new();
    private readonly Dictionary<int, Dictionary<short, uint[]>> jobs = new();
    internal static Cn110StartingEquipment For(PvfGameContent content) => Cache.GetValue(content, static c => new(c));

    private Cn110StartingEquipment(PvfGameContent content)
    {
        foreach (var source in content.ProfessionSources())
        {
            var tokens = source.Character;
            int index = Array.FindIndex(tokens, t => t.Kind == 3 && t.Text == "[create equipment list]");
            if (index < 0) continue;
            var slots = new Dictionary<short, uint[]>();
            while (++index < tokens.Length && tokens[index].Kind != 3)
            {
                var label = tokens[index];
                if (label.Kind != 6) throw new InvalidDataException("Expected starting equipment slot label");
                int start = ++index;
                while (index < tokens.Length && tokens[index].IsInteger) index++;
                short slot = label.Text switch
                {
                    "[weapon]" => 12, "[coat]" => 14, "[shoulder]" => 15, "[pants]" => 16,
                    "[shoes]" => 17, "[waist]" => 18, _ => -1
                };
                if (slot >= 0 && index > start)
                    slots.Add(slot, tokens[start..index].Select(t => checked((uint)t.Bits)).ToArray());
                index--;
            }
            jobs.Add(source.Job, slots);
        }
    }

    internal IEnumerable<(short Slot, uint Item)> Read(CharacterRecord character)
    {
        if (!jobs.TryGetValue(character.Job, out var slots)) yield break;
        foreach (var (slot, ids) in slots)
            if (character.Growth < ids.Length && ids[character.Growth] != 0)
                yield return (slot, ids[character.Growth]);
    }
}
