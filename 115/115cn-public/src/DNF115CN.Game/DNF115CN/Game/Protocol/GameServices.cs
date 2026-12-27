using DNF115CN.Game.Channels;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed class GameServices(ChannelCatalog catalog, GameServiceOptions options, IProtocolLog log)
{
	public ChannelCatalog Catalog { get; } = catalog;

	public Cn110SpecialChannelIdentity? SpecialChannelIdentity { get; set; }

	public GameServiceOptions Options { get; } = options;

	public IProtocolLog Log { get; } = log;
}
