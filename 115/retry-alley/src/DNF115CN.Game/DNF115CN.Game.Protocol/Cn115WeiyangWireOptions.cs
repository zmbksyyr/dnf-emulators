namespace DNF115CN.Game.Protocol;

public sealed record Cn115WeiyangWireOptions(string GateNoticeHex, string RemovedCompassTrailerHex, uint UnverifiedRunTail, ushort RejectionCode);
