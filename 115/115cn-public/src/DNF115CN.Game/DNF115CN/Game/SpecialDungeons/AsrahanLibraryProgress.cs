using System.IO;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public static class AsrahanLibraryProgress
{
	public sealed record State(int Records, int Primeval);

	public sealed record Clear(State After, bool RecordsDue, bool PrimevalDue);

	public static Clear Advance(PvfAsrahanLibraryCatalog rules, State before, int recordGain, int recordThreshold)
	{
		if (before.Records < 0 || before.Records >= 2L * (long)rules.MaximumGauge || before.Primeval < 0 || before.Primeval >= (long)rules.SafetyMaximum + (long)rules.PrimevalGain || (recordThreshold != 0 && recordThreshold != rules.GuideGauge && recordThreshold != rules.MaximumGauge) || recordGain < 0 || recordGain > rules.MaximumGauge || (recordThreshold == 0 && recordGain != 0) || (recordThreshold > 0 && recordGain > recordThreshold))
		{
			throw new InvalidDataException("Invalid Library progress transition");
		}
		bool flag = recordThreshold > 0 && before.Records >= recordThreshold;
		bool flag2 = before.Primeval >= rules.SafetyMaximum;
		return new Clear(checked(new State(before.Records - (flag ? recordThreshold : 0) + recordGain, before.Primeval - (flag2 ? rules.SafetyMaximum : 0) + rules.PrimevalGain)), flag, flag2);
	}
}
