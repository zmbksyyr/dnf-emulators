using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentArmory(SqliteInventoryStore store, Cn115BootstrapOptions options, PvfEquipmentArmory? catalog = null, PvfContentStore? content = null)
{
	public PvfEquipmentArmory Catalog => catalog ?? PvfEquipmentArmory.Default;

	private HashSet<uint>? michaela, diregie;

	internal int ArmorStage(uint item) =>
		michaela?.Contains(item) == true || Cn115HolyEquipmentCatalog.IsBaseItem(item)
			? 2 : diregie?.Contains(item) == true ? 1 : 0;

	public void ConfigureStages(PvfMichaelaEquipmentUpgradeCatalog second, PvfDiregieEquipmentUpgradeCatalog first)
	{
		michaela = second.Groups.Values.SelectMany(group => group.Upgrades.Values).ToHashSet();
		diregie = first.Groups.Values.SelectMany(group => group.Upgrades.Values).ToHashSet();
	}

	private int WornBaseSet(IReadOnlyList<(ItemAddress Address, uint Item)> equipped)
	{
		if (equipped.Count != 5 || content == null) return 0;
		int suit = 0;
		foreach (var (address, id) in equipped)
		{
			if (!Cn115HolyEquipmentCatalog.TryGetSet(id, out int set) || (suit != 0 && suit != set) ||
				content.FindEquipment(id) is not { } item || PvfEquipmentRules.Read(item) is not { MinimumLevel: 115 } rule ||
				rule.Type != Cn115EquipmentSlots.Type(address.Slot) || PvfNpcShopCatalog.Scalar(item, "[part set index]") != set)
				return 0;
			suit = set;
		}
		return suit;
	}

	private (IReadOnlyList<ArmoryItemRecord> Stock, byte[] Extension) Snapshot(CharacterRecord character)
	{
		byte[] extension = Convert.FromHexString(options.ArmorySnapshotExtensionHex);
		if (extension.Length != EquipmentArmoryCn115.ExtensionSize)
			throw new InvalidDataException("Invalid armory extension");
		// 仅按当前穿戴计算五件防具的阶段，库存和背包不能提升角色进度。
		var (stock, set, equipped) = store.ArmorySnapshot(character.AccountId, character.Id);
		if (character.Level >= 115 && Cn115HolyEquipmentCatalog.IsHolySetIndex(set) && Catalog.HasHolySets)
		{
			// Only repair existing unlocks. Ascended pieces have stage 2 as well
			// but, unlike a complete base suit, cannot change the active set.
			int next = WornBaseSet(equipped);
			if (next == 0) next = set;
			var bases = Cn115HolyEquipmentCatalog.AllBaseItems;
			if (next != set || stock.Count(i => i.Quantity > 0 && Cn115HolyEquipmentCatalog.IsBaseItem(i.Item)) < bases.Count)
			{
				store.ReconcileHolyArmory(character.AccountId, character.Id, set, next, bases, equipped);
				(stock, set, equipped) = store.ArmorySnapshot(character.AccountId, character.Id);
			}
		}
		BinaryPrimitives.WriteInt32LittleEndian(extension.AsSpan(60), set);
		if ((michaela == null || diregie == null) && set == 0) return (stock, extension);
		extension.AsSpan(64, 20).Clear();
		foreach (var item in equipped)
		{
			if (item.Address.Space != 3 || item.Address.Slot is < 14 or > 18) continue;
			int stage = ArmorStage(item.Item);
			BinaryPrimitives.WriteInt32LittleEndian(extension.AsSpan(64 + (item.Address.Slot - 14) * 4), stage);
		}
		return (stock, extension);
	}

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
		var (stock, extension) = Snapshot(character);
		byte[] array = EquipmentArmoryCn115.Build(from i in stock
			select new EquipmentArmoryCn115.Entry(i.Item, i.Quantity), extension);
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
