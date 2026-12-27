#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// Handles C410 (<c>ENUM_CMDPACKET_REQUEST_EVENT_SERVER_LEVEL_UP</c>, <c>0x19a</c>)
/// for <c>[level up ticket]</c> (action 39) items.
/// </summary>
public sealed class Cn115LevelUpTicketHandler(
    ICharacterStore characters,
    Cn115LevelUpTickets service,
    Cn115Inventory inventory,
    Cn115Progression? progression,
    IProtocolLog log) : IGameMessageHandler
{
    public byte Category => LevelUpTicketCn115.Category;

    public ushort OpCode => LevelUpTicketCn115.OpCode;

    public Cn115Odyssey? Odyssey { get; set; }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || frame.Length is not (21 or 29))
        {
            return;
        }
        long? accountId = connection.Session.AccountId;
        long? characterId = connection.Session.SelectedCharacterId;
        if (!accountId.HasValue || !characterId.HasValue)
        {
            return;
        }
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        CharacterRecord? character = characters.Find(accountId.Value, characterId.Value);
        if (character == null)
        {
            return;
        }
        LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
        {
            return;
        }

        bool replied = false;
        try
        {
            byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            LevelUpTicketCn115.Request request = LevelUpTicketCn115.Parse(identity);
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
            {
                throw new Cn115LevelUpTickets.FailureException(
                    LevelUpTicketCn115.ErrorInvalidState,
                    "Level-up ticket requires town");
            }
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            string operationKey = Cn110ConsumableWireReplayR134.Key(
                accountId.Value,
                characterId.Value,
                "level-up-ticket",
                sequence,
                identity);
            Cn115LevelUpTickets.Outcome outcome = service.Use(character, operationKey, identity);
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            await connection.Sink.SendAsync(
                GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(keys, OpCode, outcome.Response, encrypt: true)),
                "CN115 committed level-up ticket C410",
                ct);
            replied = true;
            if (!connection.Session.Owns(stamp) || outcome.Response.Length == 0 || outcome.Response[0] != 1)
            {
                return;
            }

            CharacterRecord updated = characters.Find(character.AccountId, character.Id)
                ?? character with { Level = outcome.NewLevel, Experience = outcome.NewExperience };

            if (Odyssey is { } odyssey && updated.IsOdyssey && updated.TutorialCompleted)
            {
                bool graduated = updated.Level >= odyssey.Catalog.MaximumLevel;
                updated = odyssey.PrepareSelection(updated);
                if (graduated)
                {
                    if (connection.Session.Owns(stamp) && inventory.CanBuildAppearance)
                    {
                        await connection.Sink.SendAsync(
                            inventory.BuildAppearance(connection, updated),
                            "CN115 level-up ticket Odyssey graduation",
                            ct);
                    }
                    if (progression != null && connection.Session.Owns(stamp))
                    {
                        await progression.SendCompletedQuestsAsync(connection, updated, ct);
                        if (connection.Session.Owns(stamp))
                        {
                            await progression.SendProgressAsync(connection, updated, ct);
                        }
                    }
                    if (connection.Session.Owns(stamp))
                    {
                        await odyssey.SendAccountAsync(connection, ct);
                    }
                }
            }

            if (connection.Session.Owns(stamp))
            {
                await inventory.SendBagsAsync(connection, updated, ct);
            }
            if (progression != null && connection.Session.Owns(stamp))
            {
                await progression.SendExperienceAsync(connection, updated, ct);
            }
            if (inventory.CanBuildAppearance && connection.CombatLevelSent != updated.Level && connection.Session.Owns(stamp))
            {
                await inventory.RefreshAsync(connection, updated, ct);
                connection.CombatLevelSent = updated.Level;
            }
            if (progression != null && connection.Session.Owns(stamp))
            {
                await progression.SendQuestsAsync(connection, updated, ct);
            }

            log.Write(
                ProtocolLogLevel.Info,
                "LEVELUP",
                $"C410 level-up ticket committed slot={request.TicketSlot} space={request.TicketSpace} item={outcome.TicketItemId} level={outcome.PreviousLevel}->{outcome.NewLevel} exp=+{outcome.GainedExp} sp=+{outcome.GainedSp} tp=+{outcome.GainedTp} replay={outcome.Replayed}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            ushort errorCode = ex is Cn115LevelUpTickets.FailureException typed
                ? typed.ErrorCode
                : LevelUpTicketCn115.ErrorCannotUse;
            log.Write(ProtocolLogLevel.Warn, "LEVELUP", $"C410 rejected (error={errorCode}): {ex.Message}", connection.ConnectionId);
            if (!replied && connection.Session.Owns(stamp))
            {
                byte[] failure = LevelUpTicketCn115.Failure(errorCode);
                await connection.Sink.SendAsync(
                    GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(keys, OpCode, failure, encrypt: true)),
                    $"CN115 rejected level-up ticket C410 error={errorCode}",
                    ct);
            }
        }
    }
}
