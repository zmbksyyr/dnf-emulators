#nullable enable
using System.Collections.Generic;
using System;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidPhase
{
    private bool IsMichaela => rules.RaidId == 15;

    private static string MichaelaLabel(string value) => value.Trim().Trim('[', ']').Trim().ToLowerInvariant();

    private bool? MatchMichaelaCompiled(PvfSection section, Event value, ref bool hasEvent)
    {
        var cells = section.Values;
        if (section.Name == "on change symbol" && cells.Count > 0)
        {
            hasEvent = true;
            return value.Name == "on change symbol" && cells.Any(c => c.Text != null && MichaelaLabel(c.Text) == value.Value);
        }
        // Inline compiled comparisons belong to raid 15. Other raid dialects keep their existing path.
        if ((section.Name == "if" || section.Name == "if object state" || section.Name == "if object type") && cells.Count == 3 && cells[0].Text != null && cells[1].Text != null)
        {
            string key = MichaelaLabel(cells[0].Text!);
            string comparison = MichaelaLabel(cells[1].Text!);
            if (section.Name != "if")
            {
                string? actual = objects.GetValueOrDefault(key);
                string? expected = cells[2].Text == null ? null : MichaelaLabel(cells[2].Text!);
                if (actual == null || expected == null) return false;
                return comparison switch { "==" => actual == expected, "!=" => actual != expected, _ => false };
            }
            int left = Symbol(key);
            int right = cells[2].Text == null ? section.Integers.Single() : Symbol(MichaelaLabel(cells[2].Text!));
            return comparison switch
            {
                "==" => left == right, "!=" => left != right, "<" => left < right,
                "<=" => left <= right, ">" => left > right, ">=" => left >= right, _ => false
            };
        }
        if (section.Name == "on kill object" && cells.All(c => c.Text != null))
        {
            hasEvent = true;
            return value.Name == "on kill object in" && cells.Any(c => MichaelaLabel(c.Text!) == MichaelaLabel(value.Value));
        }
        if (section.Name == "on clear location" && section.Integers.Length == 1)
        {
            hasEvent = true;
            return value.Name == "on clear location" && (section.Integers[0] == -1 || section.Integers[0] == value.A);
        }
        if (section.Name is "if" or "if object state" or "if object type" or "on change symbol" or "on kill object" or "on clear location")
        {
            if (!unsupported.Contains("michaela:predicate-shape:" + section.Name)) unsupported.Add("michaela:predicate-shape:" + section.Name);
            return false;
        }
        return null;
    }

    private bool ExecuteMichaelaCompiled(PvfSection section)
    {
        if (rules.Judgment != null ? ExecuteJudgment(section) : ExecuteMichaelaOpening(section)) return true;
        if (section.Name == "set object type" && section.Values.Count == 2 && section.Values.All(c => c.Text != null))
        {
            string name = MichaelaLabel(section.Values[0].Text!);
            string type = MichaelaLabel(section.Values[1].Text!);
            if (objects.GetValueOrDefault(name) != type)
            {
                objects[name] = type;
                Revision++;
                events.Enqueue(new Event("on change symbol", 0, 0, name));
            }
            return true;
        }
        if (section.Name != "set" || section.Values.Count < 2 || section.Values[0].Text == null) return false;
        var cells = section.Values;
        string key = MichaelaLabel(cells[0].Text!);
        if (cells.Count == 2)
        {
            int value = cells[1].Text == null ? section.Integers.Single() : Symbol(MichaelaLabel(cells[1].Text!));
            SetSymbol(key, value);
            return true;
        }
        if (cells.Count == 3 && cells[1].Text != null)
        {
            int operand = cells[2].Text == null ? section.Integers.Single() : Symbol(MichaelaLabel(cells[2].Text!));
            int current = Symbol(key);
            switch (MichaelaLabel(cells[1].Text!))
            {
                case "+": SetSymbol(key, checked(current + operand)); return true;
                case "-": SetSymbol(key, checked(current - operand)); return true;
            }
        }
        unsupported.Add("michaela:set-shape");
        return true;
    }
}
