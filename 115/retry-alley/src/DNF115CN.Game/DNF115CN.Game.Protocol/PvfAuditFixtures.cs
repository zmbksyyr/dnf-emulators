using System;
using System.IO;

namespace DNF115CN.Game.Protocol;

public static class PvfAuditFixtures
{
	private static Func<string, Stream>? open;

	public static bool Installed => open != null;

	public static void Install(Func<string, Stream> provider)
	{
		open = provider;
	}

	public static Stream Open(string name)
	{
		return open?.Invoke(name) ?? throw new InvalidOperationException("Install the current client PVF before reading gameplay configuration");
	}
}
