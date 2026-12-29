#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110SkillSwitches
{
    // Native RVA176bb20: five [u16 skill,u8 on/off,u8 reserved] cells.
    // Zero cells are omitted, live cells compacted, reserved bytes normalized.
    public static byte[] Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length < 20) throw new InvalidDataException("Missing skill switch snapshot");
        byte[] result = new byte[20];
        var used = new HashSet<ushort>(); int next = 0;
        for (int at = 0; at < 20; at += 4)
        {
            ushort skill = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(at));
            if (skill == 0) continue;
            if (body[at + 2] > 1 || !used.Add(skill)) throw new InvalidDataException("Invalid or repeated skill switch");
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(next), skill);
            result[next + 2] = body[at + 2]; next += 4;
        }
        return result;
    }
}

public sealed partial class Cn115Skills
{
    public void SaveSwitches(CharacterRecord character, byte[] state)
    {
        byte[] normalized = Cn110SkillSwitches.Parse(state);
        Change(character, (current, pages) =>
        {
            var known = catalog.For(current.Job).ById;
            for (int at = 0; at < 20; at += 4)
            {
                ushort id = BinaryPrimitives.ReadUInt16LittleEndian(normalized.AsSpan(at));
                if (id != 0 && !known.ContainsKey(id)) throw new InvalidDataException("Switched skill is absent from this profession");
            }
            return pages.Select(page => page with { SkillSwitches = normalized.ToArray() }).ToArray();
        });
    }

    public async Task RestoreSwitchesAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, SkillPageRecord[]? pages = null)
    {
        if (connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        byte[]? saved = (pages ?? Read(character)).Select(page => page.SkillSwitches).FirstOrDefault(state => state != null);
        if (saved == null) return;
        byte[] state = saved.ToArray();
        if (state.Length != 20) throw new InvalidDataException("Invalid saved skill switches");
        var known = catalog.For(character.Job).ById;
        for (int at = 0; at < 20; at += 4)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(at));
            if (id != 0 && !known.ContainsKey(id)) Array.Clear(state, at, 4);
        }
        if (state.All(value => value == 0)) return;
        // Native RVA10ab180: N2071, explicit 16-byte padding before encryption.
        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2071, Cn115PacketCipher.Transform(keys, 2071,
            SkillLearningCn115.Pad(state, 16), true)), "CN115 saved skill on/off switches", ct).ConfigureAwait(false);
    }
}
