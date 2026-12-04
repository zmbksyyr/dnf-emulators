using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAdventureCommittedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets) : IModuleOutcome
{
	public string Status => "Committed";

	public ImmutableArray<IModuleState> StateChanges
	{
		get
		{
			if ((object)Assets != null)
			{
				return ImmutableArray.Create((IModuleState)Account, (IModuleState)Assets);
			}
			return ImmutableArray.Create((IModuleState)Account);
		}
	}
}
