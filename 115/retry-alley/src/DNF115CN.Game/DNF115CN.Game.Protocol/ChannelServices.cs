using System.Collections.Generic;
using System.Threading;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed class ChannelServices(ChannelCatalog catalog, ChannelSessionKeyProvider keys, ChannelServiceOptions options, AccountService accounts, IProtocolLog log)
{
	private int _probeIndex = -1;

	public ChannelCatalog Catalog { get; } = catalog;

	public ChannelSessionKeyProvider Keys { get; } = keys;

	public ChannelServiceOptions Options { get; } = options;

	public AccountService Accounts { get; } = accounts;

	public IProtocolLog Log { get; } = log;

	public ChannelReplyWriter Reply { get; } = new ChannelReplyWriter(options.ReplyDialect);

	public (int Number, ChannelProbeStep Step) NextProbeStep()
	{
		IReadOnlyList<ChannelProbeStep> steps = ChannelProbePlan.Steps;
		int num = (int)((uint)Interlocked.Increment(ref _probeIndex) % steps.Count);
		return (Number: num + 1, Step: steps[num]);
	}
}
