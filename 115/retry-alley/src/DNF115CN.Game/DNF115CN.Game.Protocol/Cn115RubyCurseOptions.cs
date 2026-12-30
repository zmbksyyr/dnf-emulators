using System;
using System.IO;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RubyCurseOptions
{
	public int LocalResetDay { get; set; } = 4;

	public string PolicySource { get; set; } = "Local weekly Ruby stash, Thursday at the configured fatigue reset clock; official reset not established";

	public string ReservedCharacterHex { get; set; } = new string('0', 16);

	public int ReservedAccountValue { get; set; }

	public ushort FailureCode { get; set; }

	public Cn115RubyCurseRandomPolicy LocalRandom { get; set; } = new Cn115RubyCurseRandomPolicy();

	public void Validate()
	{
		int localResetDay = LocalResetDay;
		bool flag = ((localResetDay < 0 || localResetDay > 6) ? true : false);
		if (flag || string.IsNullOrWhiteSpace(PolicySource) || Convert.FromHexString(ReservedCharacterHex).Length != 8)
		{
			throw new InvalidDataException("Invalid explicit Ruby local policy or raw envelope");
		}
		LocalRandom.Validate();
	}
}
