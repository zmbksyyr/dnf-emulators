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

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115CreateCharacterHandler(ICharacterStore store, Cn115BootstrapOptions options, Cn115BootstrapFlow bootstrap, IProtocolLog log, PvfSkillCatalog? skills = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 5;

	public Cn115Odyssey? Odyssey { get; init; }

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
			CharacterNameCn115.CreateRequest createRequest = CharacterNameCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			if (Supported(createRequest.Job, createRequest.Growth))
			{
				byte[] checkedCharacterName = connection.CheckedCharacterName;
				if (checkedCharacterName != null && ((ReadOnlySpan<byte>)checkedCharacterName.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)createRequest.Name))
				{
					if (createRequest.Odyssey && (Odyssey == null || !Odyssey.CanCreate(valueOrDefault) || !Odyssey.CanUseChannel(connection)))
					{
						throw new InvalidDataException("Odyssey content, channel or adventurer level is unavailable");
					}
					characterCreateResult = ((store is SqliteCharacterStore sqliteCharacterStore) ? sqliteCharacterStore.Create(valueOrDefault, Cn115NameCheckHandler.DecodeName(createRequest.Name), createRequest.Name, createRequest.Job, createRequest.Growth, bootstrap.CapacityFor(valueOrDefault), createRequest.Options, createRequest.Odyssey, Odyssey?.Catalog.MaximumCharacters ?? 0, Odyssey?.Catalog.MonthlyCharacters ?? 0) : (createRequest.Odyssey ? null : store.Create(valueOrDefault, Cn115NameCheckHandler.DecodeName(createRequest.Name), createRequest.Name, createRequest.Job, createRequest.Growth, bootstrap.CapacityFor(valueOrDefault))));
				}
			}
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is InvalidDataException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "CREATE", "Unsupported or malformed creation request: " + ex.Message, connection.ConnectionId);
		}
		catch (System.Data.Common.DbException)
		{
			log.Write(ProtocolLogLevel.Error, "CREATE", "Character creation transaction failed; returning configured failure status", connection.ConnectionId);
		}
		if ((object)characterCreateResult?.Character == null)
		{
			log.Write(ProtocolLogLevel.Warn, "CREATE", characterCreateResult?.RosterCapacityReached == true
				? "Roster full; returning configured C5 failure status"
				: "Creation refused; client will see the configured failure status", connection.ConnectionId);
		}
		CharacterRecord character = characterCreateResult?.Character;
		byte[] array2;
		if (character == null)
		{
			array2 = Cn115CharacterCapacityNoticeHandler.CreationRefusal(options.CreationFailureStatus);
		}
		else
		{
			array2 = new byte[(7 + character.NameBytes.Length + 7) / 8 * 8];
			array2[0] = 1;
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), checked((ushort)character.Slot));
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(3), (uint)character.NameBytes.Length);
			character.NameBytes.CopyTo(array2, 7);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 5, Cn115PacketCipher.Transform(cn115KeyMaterial, 5, array2, encrypt: true)), "CN115 character creation result", ct).ConfigureAwait(continueOnCapturedContext: false);
		if ((object)character != null)
		{
			connection.CheckedCharacterName = null;
			await bootstrap.SendRosterAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
			log.Write(ProtocolLogLevel.Info, "CREATE", $"Created local character id={character.Id} slot={character.Slot} job={character.Job} growth={character.Growth}", connection.ConnectionId);
		}
	}
}
