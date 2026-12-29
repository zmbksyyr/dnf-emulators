namespace DNF115CN.Persistence;

/// <summary>
/// A PVF-authored creature evolution applied as part of quest completion.
/// The source instance remains stable; both inventory and item_creature must
/// agree on the source row before the transaction can commit.
/// </summary>
public sealed record CreatureEvolutionChange(
    long Instance,
    uint SourceItem,
    uint OutputItem,
    byte[] SourceState,
    byte[] OutputState,
    uint OutputExperience);
