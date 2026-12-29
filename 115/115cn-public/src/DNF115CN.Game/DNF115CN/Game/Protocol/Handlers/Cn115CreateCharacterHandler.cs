using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115CreateCharacterHandler(ICharacterStore store, Cn115BootstrapOptions options, Cn115BootstrapFlow bootstrap, IProtocolLog log, PvfSkillCatalog? skills = null) : IGameMessageHandler
{
	private const ushort SlotsFullStatus = 4;

	private const ushort GenericCreationFailureStatus = 18;

	private const ushort DuplicateNameStatus = 24;

	private const ushort LegacySecurityDelayStatus = 105;

	public byte Category => 1;

	public ushort OpCode => 5;

	public Cn115Odyssey? Odyssey { get; set; }

	private bool Supported(byte job, byte growth)
	{
		if (!options.SupportedCreationJobs.Contains(job))
		{
			return false;
		}
		if (skills == null)
		{
			return true;
		}
		PvfSkillCatalog.Profession profession = skills.Professions.SingleOrDefault((PvfSkillCatalog.Profession p) => p.Job == job);
		if ((object)profession != null)
		{
			return profession.Growths.Contains(growth);
		}
		return false;
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!options.CreationEnabled || connection.Session.State != SessionState.RosterReady)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterCreateResult characterCreateResult = null;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			CharacterNameCn115.CreateRequest createRequest = CharacterNameCn115.ParseCreate(array);
			if (Supported(createRequest.Job, createRequest.Growth))
			{
				ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				string key = Cn110CharacterLifecycleReplayR143.Resolve(valueOrDefault, 0L, "character-create", sequence, array);
				Cn110CharacterLifecycleReplayR143.CreateReplay createReplay = Cn110CharacterLifecycleReplayR143.ReplayCreate(valueOrDefault, key, array);
				if (createReplay != null)
				{
					characterCreateResult = new CharacterCreateResult(createReplay.Outcome, createReplay.Character);
				}
				else
				{
					byte[] checkedCharacterName = connection.CheckedCharacterName;
					if (checkedCharacterName == null || !((ReadOnlySpan<byte>)checkedCharacterName.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)createRequest.Name))
					{
						throw new InvalidDataException("Character name was not checked in this roster generation");
					}
					if (createRequest.Odyssey && (Odyssey == null || !Odyssey.CanCreate(valueOrDefault) || (Odyssey.ChannelType != null && !Odyssey.CanUseChannel(connection))))
					{
						throw new InvalidDataException("Odyssey content, channel, or adventurer level is unavailable");
					}
					using (Cn110CharacterLifecycleReplayR143.BeginCreate(valueOrDefault, key, array))
					{
						if (store is SqliteCharacterStore sqliteCharacterStore)
						{
							characterCreateResult = sqliteCharacterStore.Create(valueOrDefault, Cn115NameCheckHandler.DecodeName(createRequest.Name), createRequest.Name, createRequest.Job, createRequest.Growth, bootstrap.CapacityFor(valueOrDefault), createRequest.Options, createRequest.Odyssey, Odyssey?.Catalog.MaximumCharacters ?? 0, Odyssey?.Catalog.MonthlyCharacters ?? 0, Odyssey?.CreationLimitsWaived ?? false);
						}
						else
						{
							characterCreateResult = (createRequest.Odyssey ? null : store.Create(valueOrDefault, Cn115NameCheckHandler.DecodeName(createRequest.Name), createRequest.Name, createRequest.Job, createRequest.Growth, bootstrap.CapacityFor(valueOrDefault)));
						}
					}
					if (store is SqliteCharacterStore && (object)characterCreateResult != null && (object)characterCreateResult.Character == null)
					{
						Cn110CharacterLifecycleReplayR143.RecordCreateFailure(valueOrDefault, key, array, characterCreateResult.Outcome);
					}
				}
			}
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is InvalidDataException || ex is InvalidOperationException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "CREATE", "Unsupported or malformed creation request: " + ex.Message, connection.ConnectionId);
		}
		CharacterRecord character = characterCreateResult?.Character;
		ushort num = ResolveFailureStatus(characterCreateResult);
		if ((object)character == null)
		{
			log.Write(ProtocolLogLevel.Warn, "CREATE", $"Creation refused (outcome={characterCreateResult?.Outcome.ToString() ?? "Rejected"}, status={num})", connection.ConnectionId);
		}
		byte[] array2 = new byte[((object)character == null) ? 3 : (7 + character.NameBytes.Length)];
		array2[0] = (((object)character != null) ? ((byte)1) : ((byte)0));
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), ((object)character == null) ? num : checked((ushort)character.Slot));
		if ((object)character != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(3), (uint)character.NameBytes.Length);
			character.NameBytes.CopyTo(array2, 7);
		}
		byte[] array3 = new byte[(array2.Length + 7) / 8 * 8];
		array2.CopyTo(array3, 0);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 5, Cn115PacketCipher.Transform(cn115KeyMaterial, 5, array3, encrypt: true)), "CN115 character creation result", ct).ConfigureAwait(continueOnCapturedContext: false);
		if ((object)character != null)
		{
			connection.CheckedCharacterName = null;
			await bootstrap.SendRosterAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
			log.Write(ProtocolLogLevel.Info, "CREATE", $"Created local character id={character.Id} slot={character.Slot} job={character.Job} growth={character.Growth}", connection.ConnectionId);
		}
	}

	private ushort ResolveFailureStatus(CharacterCreateResult? result)
	{
		if (result != null)
		{
			if (result.Outcome == CharacterCreateOutcome.NameTaken)
			{
				return 24;
			}
			if (result.Outcome == CharacterCreateOutcome.SlotsFull)
			{
				return 4;
			}
		}
		ushort creationFailureStatus = options.CreationFailureStatus;
		if (creationFailureStatus != 0 && creationFailureStatus != 105)
		{
			return creationFailureStatus;
		}
		return 18;
	}
}
