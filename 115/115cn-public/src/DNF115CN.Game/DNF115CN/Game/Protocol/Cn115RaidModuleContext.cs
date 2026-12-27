using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115RaidModuleContext(PvfGameContent Content, Cn115RaidDirectory Raids, Cn115PartyDirectory Parties, ICharacterStore Characters, SqliteConnectionFactory Database, Cn115RaidProjection Projection, IProtocolLog Log);
