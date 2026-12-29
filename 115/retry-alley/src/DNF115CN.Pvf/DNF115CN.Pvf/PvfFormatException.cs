using System;

namespace DNF115CN.Pvf;

public sealed class PvfFormatException : Exception
{
	public PvfFormatException(string message)
		: base(message)
	{
	}

	public PvfFormatException(string message, Exception inner)
		: base(message, inner)
	{
	}
}
