namespace DNF115CN.Server.Configuration;

public sealed class DiagnosticsConfig
{
	public bool CaptureWire { get; set; } = true;

	public string LogDirectory { get; set; } = "logs";

	public int DumpMaxBytes { get; set; } = 2048;

	public bool DumpRawReads { get; set; } = false;

	public bool LogPackets { get; set; } = false;
}
