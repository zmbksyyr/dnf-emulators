using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AsrahanLibraryOptions
{
	public int DisconnectSeconds { get; set; } = 300;

	public decimal EpicPercent { get; set; }

	public decimal FusionPercent { get; set; }

	public decimal PrimevalPercent { get; set; }

	public decimal MaterialPercent { get; set; }

	public bool UniformRecordsGain { get; set; }

	public bool RecordsEpicFusion { get; set; }

	public string? Source { get; set; }

	public string PreviewReservedHex { get; set; } = new string('0', 22);

	public string PreviewSource { get; set; } = "CN115 N1766/00774A90; opaque bytes zero, semantics unverified";

	public void Validate()
	{
		if (DisconnectSeconds <= 0 || new decimal[4] { EpicPercent, FusionPercent, PrimevalPercent, MaterialPercent }.Any((decimal p) => p < 0m || p > 100m) || (UniformRecordsGain && !RecordsEpicFusion) || EpicPercent + FusionPercent + PrimevalPercent > 100m || Convert.FromHexString(PreviewReservedHex).Length != 11 || string.IsNullOrWhiteSpace(PreviewSource) || ((EpicPercent + FusionPercent + PrimevalPercent + MaterialPercent > 0m || UniformRecordsGain || RecordsEpicFusion) && string.IsNullOrWhiteSpace(Source)))
		{
			throw new InvalidDataException("Library local test probabilities require bounds and explicit provenance");
		}
	}
}
