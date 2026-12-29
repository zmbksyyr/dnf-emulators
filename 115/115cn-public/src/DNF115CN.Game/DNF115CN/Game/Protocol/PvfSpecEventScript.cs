using System;

namespace DNF115CN.Game.Protocol;

public sealed record PvfSpecEventScript(int Event, PvfSpecWindow Window, string Edition, int LevelLimit, string MailTitle, DateTime? From, DateTime? Until, PvfSpec[] Specs);
