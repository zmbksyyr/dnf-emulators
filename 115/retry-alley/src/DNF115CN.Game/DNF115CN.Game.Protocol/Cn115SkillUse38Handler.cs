#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Current-client C1/38 active-skill use, sent by sub_1455B8FA0.</summary>
public sealed class Cn115SkillUse38Handler(SqliteSkillUseStore store, PvfSkillCatalog catalog,
    IProtocolLog log) : IGameMessageHandler
{
    public sealed record Request(byte SourceByte, ushort SkillId, ushort ReportedCooldown,
        ushort RandomWord, byte ObjectByte, ushort ReportedLevel, byte ObjectComparison, byte[] Bytes);

    public byte Category => 1;
    public ushort OpCode => 38;

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (11 or 12) || (body.Length == 12 && body[11] != 0))
            throw new InvalidDataException("C38 expected 11 logical bytes and one zero cipher pad byte");
        ushort skill = BinaryPrimitives.ReadUInt16LittleEndian(body[1..]);
        ushort random = BinaryPrimitives.ReadUInt16LittleEndian(body[5..]);
        if (skill == 0 || random > 32767 || body[10] > 1)
            throw new InvalidDataException("C38 invalid skill/random word/object comparison");
        return new Request(body[0], skill, BinaryPrimitives.ReadUInt16LittleEndian(body[3..]), random,
            body[7], BinaryPrimitives.ReadUInt16LittleEndian(body[8..]), body[10], body[..11].ToArray());
    }

    public static SqliteSkillUseStore.Rule Resolve(PvfSkillCatalog catalog, CharacterRecord character,
        SkillPageRecord[]? pages, ushort skillId)
    {
        var profession = catalog.For(character.Job);
        if (!profession.ById.TryGetValue(skillId, out var skill) || skill.Passive || skill.Expert
            || skill.RequiredLevel > character.Level)
            throw new InvalidDataException("C38 unavailable active profession skill");
        int level = catalog.FreeSkills(character, character.Awakening).GetValueOrDefault(skillId);
        // [SERVER_POLICY] Until a separate active-page owner is established, a skill
        // learned in either persisted page is usable. Native source byte is opaque.
        if (pages != null)
            level = Math.Max(level, pages.SelectMany(page => page.Skills)
                .Where(learned => learned.Id == skillId).Select(learned => (int)learned.Level).DefaultIfEmpty(0).Max());
        if (level == 0) throw new InvalidDataException("C38 skill is not learned");
        return new SqliteSkillUseStore.Rule(level, skill.BaseCooldownMilliseconds());
    }

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return Task.CompletedTask;
        try
        {
            Request request = Parse(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            var result = store.Use(account, character, request.SkillId, request.Bytes,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                (owned, pages) => Resolve(catalog, owned, pages, request.SkillId));
            if(result.Outcome=="accepted" && connection.QuestAdventure is {Loaded:true,Settled:false,Clear:false} run &&
                !run.Profile.IsBoostUpTraining && Cn115MainMissionBusiness.Proper(run.Profile))
                Cn115MainMissionBusiness.Record(connection,new MainMissionSignal($"skill-use:{character}:{request.SkillId}:{result.Uses}",
                    "use skill",Dungeon:run.Profile.Id,Proper:true),log);
            log.Write(ProtocolLogLevel.Info, "SKILL-USE",
                $"C38 consumed skill={request.SkillId} outcome={result.Outcome} uses={result.Uses} readyAt={result.ReadyAt}", connection.ConnectionId);
            // C38 is one-way. Current S0/38 is the independent monster-death packet.
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException
            or JsonException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "SKILL-USE", $"C38 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;
    }
}
