#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Skills
{
    // Names are the profession skill-list stems targeted by the 1.1.0 extra-preset manifest.
    private static bool HasExtraComboLayout(string name) => name is "archer" or "atfighter" or "atgunner" or "atmage"
        or "atpriest" or "atswordman" or "demoniclancer" or "fighter" or "gunblader" or "gunner" or "imperialknight"
        or "knight" or "mage" or "priest" or "swordman" or "thief";

    private static bool ActiveCell(PvfSkillCatalog.Profession profession, ushort id) =>
        id == ushort.MaxValue || (id is > 0 and <= 32767 and not (>= 452 and <= 460)
                                  && profession.ById.TryGetValue(id, out var skill) && !skill.Passive);

    public byte[] ExtraComboSnapshot(long account, long character)
    {
        var owner = Owned(account, character);
        return EncodeExtraCombos(owner, ReadReadOnly(owner));
    }

    public byte[] SaveExtraCombo(long account, long character, byte[] body)
    {
        if (character is <= 0 or > ushort.MaxValue || body.Length != 24 || !body.AsSpan(0, 4).SequenceEqual("CNCP"u8)
            || BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)) != 1
            || BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6)) != (ushort)character
            || body[9] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(22)) != 0)
            throw new InvalidDataException("Invalid CNCP header, character or reserved field");
        byte page = body[8];
        ushort key = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(10));
        ushort[] entry = new ushort[5];
        for (int i = 0; i < entry.Length; i++)
            entry[i] = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(12 + i * 2));
        if (page > 1 || key is < 453 or > 460 || entry[4] > 5000)
            throw new InvalidDataException("Invalid extra combo page, skill or interval");

        // Validate in the effective skill view, but persist only the preset delta.
        // Saving a preset must not prune older skills or dormant customization.
        byte[] snapshot = [];
        store.ChangeCharacter(account, character, Initialize, (current, pages) =>
        {
            if (pages.Length != 2) throw new InvalidDataException("Invalid skill page count");
            var view = Reconcile(current, pages);
            var profession = catalog.For(current.Job);
            if (!HasExtraComboLayout(profession.Name) || !profession.ById.ContainsKey(key)
                || !view[page].Skills.Any(s => s.Id == key))
                throw new InvalidDataException("Extra combo preset is unavailable on this profession or skill page");
            if (entry.Take(4).Any(id => !ActiveCell(profession, id)))
                throw new InvalidDataException("Inactive, recursive or unknown combo cell");
            var cells = new Dictionary<ushort, ushort[]>(pages[page].ComboPresets ?? new());
            if (entry.Take(4).All(id => id == ushort.MaxValue)) cells.Remove(key);
            else cells[key] = entry;
            pages[page] = pages[page] with { ComboPresets = cells.Count == 0 ? null : cells };
            view[page] = view[page] with { ComboPresets = pages[page].ComboPresets };
            snapshot = EncodeExtraCombos(current, view);
            return (current.Awakening, pages);
        });
        return snapshot;
    }

    private byte[] EncodeExtraCombos(CharacterRecord owner, SkillPageRecord[] pages)
    {
        var profession = catalog.For(owner.Job);
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);
        writer.Write("CNCP"u8);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write(checked((uint)owner.Id));
        ushort count = 0;
        for (byte p = 0; p < pages.Length; p++)
        {
            if (!HasExtraComboLayout(profession.Name) || pages[p].ComboPresets == null) continue;
            foreach (var pair in pages[p].ComboPresets!.OrderBy(pair => pair.Key))
            {
                var cells = pair.Value;
                if (pair.Key is < 453 or > 460 || !pages[p].Skills.Any(s => s.Id == pair.Key)
                    || cells is not { Length: 5 } || cells[4] > 5000 || !cells.Take(4).All(id => ActiveCell(profession,id))) continue;
                writer.Write(p);
                writer.Write((byte)0);
                writer.Write(pair.Key);
                foreach (ushort cell in cells) writer.Write(cell);
                writer.Write((ushort)0);
                count++;
            }
        }
        ms.Position = 6;
        writer.Write(count);
        return ms.ToArray();
    }
}
