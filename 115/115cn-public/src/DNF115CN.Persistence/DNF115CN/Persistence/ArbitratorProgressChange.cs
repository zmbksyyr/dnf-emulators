namespace DNF115CN.Persistence;

public sealed record ArbitratorProgressChange(SavedArbitratorProgress Expected, int Gauge, int Safety, int MaximumGauge, int MaximumSafety);
