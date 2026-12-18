namespace Serve100.Game;

public sealed record LocalAdventureCommittedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets) : SessionCommand;
