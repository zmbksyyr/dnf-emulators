namespace DNF115CN.Persistence;

public sealed record CreatureExperienceChange(long Instance, uint Item, uint Expected, uint Value, uint Maximum, byte[] ExpectedItemState);
