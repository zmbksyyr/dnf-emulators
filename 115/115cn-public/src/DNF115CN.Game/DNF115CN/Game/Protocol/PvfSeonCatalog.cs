namespace DNF115CN.Game.Protocol;

public sealed class PvfSeonCatalog
{
	public PvfWhiteCloudCatalog? WhiteCloud { get; }

	public PvfSolidarisCatalog? Solidaris { get; }

	public PvfNoblesseDuskCatalog? Dusk { get; }

	public PvfSeonDungeon Common { get; }

	public string Fingerprint { get; }

	public string Content { get; }

	public PvfSeonCatalog(PvfWhiteCloudCatalog rules)
	{
		WhiteCloud = rules;
		Common = rules.Common;
		Fingerprint = rules.Fingerprint;
		Content = "special:WhiteCloud";
	}

	public PvfSeonCatalog(PvfSolidarisCatalog rules)
	{
		Solidaris = rules;
		Common = rules.Common;
		Fingerprint = rules.Fingerprint;
		Content = "special:Solidaris";
	}

	public PvfSeonCatalog(PvfNoblesseDuskCatalog rules)
	{
		Dusk = rules;
		Common = rules.Common;
		Fingerprint = rules.Fingerprint;
		Content = "special:NoblesseDusk";
	}
}
