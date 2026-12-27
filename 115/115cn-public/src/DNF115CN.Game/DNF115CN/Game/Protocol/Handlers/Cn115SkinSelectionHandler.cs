using System;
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

public sealed class Cn115SkinSelectionHandler(ICharacterStore characters, Cn115Skins skins, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1565;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, id);
		if ((object)characterRecord == null || frame.Length != 101)
		{
			return;
		}
		LogicalSession.IdentityStamp expected = connection.Session.ReadIdentity();
		if (expected.Account != characterRecord.AccountId || expected.Character != characterRecord.Id || !connection.Session.Owns(expected))
		{
			return;
		}
		byte[] plain = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		try
		{
			SkinStorageCn115.Selection request = skins.Select(characterRecord, plain);
			if (connection.Session.Owns(expected))
			{
				await skins.SendSelectionAsync(connection, characterRecord, request, ct);
				log.Write(ProtocolLogLevel.Info, "SKINS", $"Saved selection character={id} category={request.Category} context={request.Context}", connection.ConnectionId);
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is SqliteException) ? true : false)
		{
			string details = string.Empty;
			if (plain.Length == 88)
			{
				SkinStorageCn115.Selection selection = SkinStorageCn115.Parse(plain);
				string ids = string.Join(",", selection.Ids.Select((uint v, int idx) => (idx, v)).Where(p => p.v != 0).Select(p => $"{p.idx}={p.v}"));
				details = $" (category={selection.Category}, context={selection.Context}, ids=[{ids}])";
			}
			log.Write(ProtocolLogLevel.Warn, "SKINS", $"Selection not applied{details}: {ex.Message}", connection.ConnectionId);
		}
	}
}
