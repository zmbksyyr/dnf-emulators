using System;
using System.Collections.Generic;
using System.IO;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class MichaelaOutcomeGuard
{
	public enum Outcome
	{
		None,
		Cleared,
		Failed
	}

	public sealed record Checkpoint(Guid RunId, string RulesFingerprint, long LastRevision, Outcome Result);

	private readonly PvfMichaelaCatalog rules;

	public Guid RunId { get; }

	public long LastRevision { get; private set; } = -1L;

	public Outcome Result { get; private set; }

	public MichaelaOutcomeGuard(PvfMichaelaCatalog rules, Guid runId)
	{
		this.rules = rules ?? throw new ArgumentNullException("rules");
		if (runId == Guid.Empty)
		{
			throw new ArgumentException("Missing run identity", "runId");
		}
		RunId = runId;
	}

	public bool Observe(Guid runId, long revision, IReadOnlyDictionary<string, int> symbols, IReadOnlyDictionary<string, string> objects, string? changedSymbol)
	{
		if (runId != RunId || revision <= LastRevision || revision < 0 || Result != Outcome.None)
		{
			return false;
		}
		bool flag = rules.IsClear(symbols, objects, changedSymbol);
		bool flag2 = rules.IsFailed(symbols, objects, changedSymbol);
		if (flag & flag2)
		{
			throw new InvalidDataException("Inconsistent Michaela terminal predicates; do not settle");
		}
		LastRevision = revision;
		Result = (flag ? Outcome.Cleared : (flag2 ? Outcome.Failed : Outcome.None));
		return Result != Outcome.None;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(RunId, rules.Fingerprint, LastRevision, Result);
	}

	public static MichaelaOutcomeGuard Restore(PvfMichaelaCatalog rules, Checkpoint saved)
	{
		if (saved.RulesFingerprint != rules.Fingerprint || saved.LastRevision < -1 || !Enum.IsDefined(saved.Result) || (saved.Result != Outcome.None && saved.LastRevision < 0))
		{
			throw new InvalidDataException("Invalid Michaela outcome checkpoint");
		}
		return new MichaelaOutcomeGuard(rules, saved.RunId)
		{
			LastRevision = saved.LastRevision,
			Result = saved.Result
		};
	}
}
