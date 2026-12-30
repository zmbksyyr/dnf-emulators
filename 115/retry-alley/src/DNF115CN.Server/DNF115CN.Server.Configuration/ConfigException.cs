using System;

namespace DNF115CN.Server.Configuration;

public sealed class ConfigException : Exception
{
	public ConfigException(string message)
		: base(message)
	{
	}
}
