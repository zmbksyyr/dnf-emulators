using DNF115CN.Persistence.Model;

namespace DNF115CN.Game.Accounts;

public sealed record LoginAttempt(LoginOutcome Outcome, LoginSessionRecord? Session);
