using System;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class GameServices(ChannelCatalog catalog, GameServiceOptions options, IProtocolLog log)
{
	/// <summary>One startup-prepared main-database authority shared by all guild handlers.</summary>
	public Cn115GuildHostRuntime? GuildRuntime { get; set; }

	/// <summary>Explicit startup binding: authoritative realms, durable create and verified projection. Null keeps creation gated.</summary>
	public Cn115GuildCreateRegistration.Dependencies? GuildCreation { get; set; }

	public ChannelCatalog Catalog { get; } = catalog;

	public GameServiceOptions Options { get; } = options;

	public IProtocolLog Log { get; } = log;

	public PvfQuestChain? QuestChain { get; set; }

	/// <summary>PVF-backed canonical item-state factory used by title-book achievement grants.</summary>
	public Func<uint, byte[]>? TitleItemStateFactory { get; set; }

	/// <summary>The main SQLite path resolved from ServerConfig; used by protocol sidecars that attach during GameDispatcher construction.</summary>
	public string? MainDatabasePath { get; set; }

	public Cn115MainMissionService? MainMissions { get; init; }

	public Cn115TitleUseRuntime? TitleUseRuntime { get; set; }

	/// <summary>The host's existing PVF-backed inventory used by native auction preparation.</summary>
	public Cn115Inventory? AuctionInventory { get; set; }

	/// <summary>The host's authoritative character store; no sidecar database is reconstructed.</summary>
	public ICharacterStore? AuctionCharacters { get; set; }

	/// <summary>Current-PVF auction bundle grouping used by the native C1844 preview.</summary>
	public PvfAuctionBundleCatalog? AuctionBundleCatalog { get; set; }
}
