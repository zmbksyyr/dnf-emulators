#nullable enable annotations
namespace DNF115CN.Game.Protocol;

public sealed record ActivityView(int Id, string Name, string NameSource, string Hint, string Code, string Region, string Path, string Form, byte Category, string Window, string WindowSource, long? PeriodStartsAt, long? PeriodEndsAt, bool Default, string Mode, long? StartsAt, long? EndsAt, string? Title, bool Calendar, int Revision, long? UpdatedAt, bool Active, bool Detailed)
{
    public Cn115LocalActivityCalendar.Projection? LocalWindow { get; init; }
    public Cn115LocalActivityCalendar.Projection? LocalSeason { get; init; }
    public bool? InLocalSeason { get; init; }
}
