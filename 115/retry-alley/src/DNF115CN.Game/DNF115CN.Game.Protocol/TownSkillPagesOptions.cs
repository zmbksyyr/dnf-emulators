using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Per-job N19 skill pages (<c>townSkillPagesByJob</c>). Page 0 and page 1 are independent:
/// the client keeps two skill-bar presets and submits moves per page (opcode 28), so a job
/// may declare different skills/slots on either page.
/// </summary>
public sealed class TownSkillPagesOptions
{
	public List<TownSkillPageOptions> Pages { get; set; } = new List<TownSkillPageOptions>();

	/// <summary>Overrides <c>townSkillPassiveIds</c> for this job; null keeps the global list.</summary>
	public List<ushort>? PassiveIds { get; set; }
}

/// <summary>
/// One N19 page in the same triple notation as <c>townSkillSlots</c>/<c>townSkillsHex</c>/
/// <c>townSkillCommandsHex</c>: <c>Slots[i]</c> pairs with the i-th 3-byte
/// (little-endian id, level) record in <c>SkillsHex</c> and with <c>CommandsHex[i]</c>.
/// </summary>
public sealed class TownSkillPageOptions
{
	public List<byte> Slots { get; set; } = new List<byte>();

	public string SkillsHex { get; set; } = string.Empty;

	public string[] CommandsHex { get; set; } = Array.Empty<string>();
}
