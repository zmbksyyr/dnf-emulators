using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record QuestTournament(TournamentParticipant[] Enemies, TournamentItem[] Rewards, uint GoldRate, short X, short Y, Cn110TournamentAdmission? Admission = null);
