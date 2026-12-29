namespace DNF115CN.Persistence;

public sealed record WatcherGaugeChange(SavedWatcherGauge Expected, int Gauge, int Maximum);
