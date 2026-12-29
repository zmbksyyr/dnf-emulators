using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record PvfPassEvents(PvfPassEvent[] Passes)
{
	public const int System = 2762;

	public const int Desert = 2763;

	public PvfPassEvent? Find(int eventId)
	{
		return Passes.FirstOrDefault((PvfPassEvent p) => p.Event == eventId);
	}
}
