namespace PvfLib;

public class UnpackResult
{
	public int Total { get; set; }

	public int Extracted { get; set; }

	public int Skipped { get; set; }

	public int Errors { get; set; }

	public string LastError { get; set; }
}
