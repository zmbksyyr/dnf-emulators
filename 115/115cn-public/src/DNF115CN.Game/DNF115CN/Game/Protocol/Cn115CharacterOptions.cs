using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115CharacterOptions(SqliteCharacterOptionStore store, IProtocolLog log)
{
	public CharacterOptionsCn115.Group[] Restore(long account, long character)
	{
		CharacterOptionRecord[] rows = store.Read(account, character);
		return new byte[3] { 18, 19, 20 }.Select((byte g) => new CharacterOptionsCn115.Group(g, (from r in rows
			where r.Group == g && r.Key < CharacterOptionsCn115.Capacity(g)
			select new ClientSettingsCn115.Entry(r.Key, r.Value)).ToArray())).ToArray();
	}

	public void Save(GameConnectionState c, ReadOnlySpan<byte> plain)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		try
		{
			ClientSettingsCn115.Request request = CharacterOptionsCn115.Parse(plain);
			byte b = (byte)request.RawTag;
			bool flag = store.Save(valueOrDefault, valueOrDefault2, b, request.Entries.Select((ClientSettingsCn115.Entry e) => new ClientSettingRecord(e.Key, e.Value)).ToArray());
			log.Write(flag ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "CHARACTER_OPTIONS", $"C2377 group={b} entries={request.Entries.Length} saved={flag}", c.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "CHARACTER_OPTIONS", "C2377 rejected: " + ex.Message, c.ConnectionId);
		}
	}
}
