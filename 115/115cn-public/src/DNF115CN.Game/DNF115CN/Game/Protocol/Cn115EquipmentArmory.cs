using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentArmory(SqliteInventoryStore store, Cn115BootstrapOptions options, PvfEquipmentArmory? catalog = null)
{
	public PvfEquipmentArmory Catalog => catalog ?? PvfEquipmentArmory.Default;

	public void Initialize(CharacterRecord character)
	{
		if (!store.InitializeArmory(character.AccountId, character.Id, Catalog.Initial))
		{
			throw new InvalidDataException("Armory character ownership changed");
		}
	}

	public ArmoryChange[] DestructionCredit(CharacterRecord character, PvfContentRecord source)
    {
        var rule = PvfEquipmentRules.Read(source);
        if (rule?.MinimumLevel != 115 || rule.Type is not ("[weapon]" or "[coat]" or "[pants]" or "[waist]" or
            "[shoulder]" or "[shoes]" or "[amulet]" or "[wrist]" or "[ring]" or "[support]" or "[magic stone]" or "[earring]"))
            return [];
        uint id = checked((uint)source.Id);
        uint maximum = Catalog.Maximum(source);
        if (maximum == 0) return [];
        Initialize(character);
        uint current = store.Armory(character.AccountId, character.Id).SingleOrDefault(row => row.Item == id)?.Quantity ?? 0;
        return current < maximum ? [new(id, current, 1, maximum)] : [];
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

	public Func<GameConnectionState, CharacterRecord, CancellationToken, Task>? SendExtractionUsage { get; set; }

	public async Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		await connection.Sink.SendAsync(Build(connection, character), "CN115 character equipment armory", ct);
        if (SendExtractionUsage != null) await SendExtractionUsage(connection, character, ct);
	}
}
