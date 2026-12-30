namespace DNF115CN.Game.Protocol;

public sealed record GmWriteResult(bool Ok, string? Error = null, object? Detail = null)
{
	public static GmWriteResult Fail(string error)
	{
		return new GmWriteResult(Ok: false, error);
	}

	public static GmWriteResult Done(object? detail = null)
	{
		return new GmWriteResult(Ok: true, null, detail);
	}
}
