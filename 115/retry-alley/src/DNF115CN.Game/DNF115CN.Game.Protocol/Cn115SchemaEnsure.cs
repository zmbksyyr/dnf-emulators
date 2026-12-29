using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115SchemaEnsure
{
	public static void Run(SqliteConnectionFactory factory)
	{
		ArgumentNullException.ThrowIfNull(factory);

		new Cn115ExpertStoreStore(factory).EnsureSchema();
		Cn115ExpertShopStore.EnsureShopTables(factory);
		new Cn115FriendStore(factory).EnsureSchema();
		Cn115FriendGroupStore.EnsureSchema(factory);
		Cn115FriendMemberStore.EnsureSchema(factory);
		new Cn115CollectBoxStore(factory).EnsureSchema();
		new Cn115GoldCarryStore(factory).EnsureSchema();
		new Cn115EndkeeperStore(factory).EnsureSchema();
		new Cn115ServerModStore(factory).EnsureSchema();
		new Cn115AuraTeleportStore(factory).EnsureSchema();
		new Cn115CargoTransportStore(factory).EnsureSchema();
		new Cn115MoodStore(factory).EnsureSchema();
		new Cn115EliteCompanionStore(factory).EnsureSchema();
		new Cn115ExplorerNameStore(factory).EnsureSchema();
		new Cn115SocialStore(factory).EnsureSchema();
		var inventory = new SqliteInventoryStore(factory);
		inventory.EnsureGoldSellSchema();
		inventory.EnsureTutorialReceipts();
	}
}
