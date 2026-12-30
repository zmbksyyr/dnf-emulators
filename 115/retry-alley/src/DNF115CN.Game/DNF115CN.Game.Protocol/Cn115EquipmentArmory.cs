using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentArmory(SqliteInventoryStore store, Cn115BootstrapOptions options)
{
	public void Initialize(CharacterRecord character)
	{
		if (!store.InitializeArmory(character.AccountId, character.Id, PvfEquipmentArmory.Default.Initial))
		{
			throw new InvalidDataException("Armory character ownership changed");
		}
	}

	public byte[] Build(GameConnectionState connection, CharacterRecord character)
	{
		Initialize(character);
		byte[] array = EquipmentArmoryCn115.Build(from i in store.Armory(character.AccountId, character.Id)
			select new EquipmentArmoryCn115.Entry(i.Item, i.Quantity), Convert.FromHexString(options.ArmorySnapshotExtensionHex));
		using MemoryStream memoryStream = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(array);
		}
		byte[] array2 = memoryStream.ToArray();
		byte[] array3 = new byte[(array2.Length + 7) / 8 * 8];
		array2.CopyTo(array3, 0);
		return GamePacketCn115.Seal(0, 2610, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 2610, array3, encrypt: true), compressed: true);
	}

	public Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		return connection.Sink.SendAsync(Build(connection, character), "CN115 character equipment armory", ct);
	}
}
