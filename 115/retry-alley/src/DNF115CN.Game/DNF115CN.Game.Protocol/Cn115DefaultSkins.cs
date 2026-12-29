using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DefaultSkins
{
	private sealed record Entry(uint Id, string Path);

	private sealed record Catalog(int Schema, Entry[] Defaults);

	private readonly uint[] defaults;

	private readonly byte[] trailer;

	public Cn115DefaultSkins(string catalogPath, string trailerHex)
		: this(PvfCatalogInput.Read(catalogPath), trailerHex)
	{
	}

	public Cn115DefaultSkins(JsonElement source, string trailerHex)
	{
		Catalog catalog = source.Deserialize<Catalog>(new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Missing default skin catalog");
		string[] second = new string[3] { "skin/partyframe/default.skn", "skin/partyrequestframe/default.skn", "skin/characterinfobg/default.skn" };
		if (catalog.Schema != 1 || !catalog.Defaults.Select((Entry d) => d.Path).SequenceEqual(second))
		{
			throw new InvalidDataException("Invalid PVF default skin ordering");
		}
		defaults = catalog.Defaults.Select((Entry d) => d.Id).ToArray();
		trailer = Convert.FromHexString(trailerHex);
		DefaultSkinCn115.Owned(defaults, trailer);
	}

	public async Task SendAsync(GameConnectionState connection, byte[] keys, CancellationToken ct)
	{
		await Send(1545, DefaultSkinCn115.Owned(defaults, trailer));
		await Send(1546, DefaultSkinCn115.Equipped(defaults, trailer));
		Task Send(ushort op, byte[] body)
		{
			return connection.Sink.SendAsync(GamePacketCn115.Seal(0, op, Cn115PacketCipher.Transform(keys, op, body, encrypt: true)), "CN115 PVF default frame/background skins", ct);
		}
	}
}
