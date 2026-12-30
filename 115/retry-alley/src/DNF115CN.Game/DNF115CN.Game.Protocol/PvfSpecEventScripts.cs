using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record PvfSpecEventScripts(PvfSpecEventScript[] Events, PvfWanderingBandTown? Town = null)
{
	public const int WanderingBand = 388;

	public const int Michaela = 510;

	public const int Labyrinth = 2666;

	public const int WanderingBandTown = 2833;

	public const uint PointItem = 123456789u;

	public PvfSpecEventScript? Find(int id)
	{
		return Events.FirstOrDefault((PvfSpecEventScript e) => e.Event == id);
	}
}
