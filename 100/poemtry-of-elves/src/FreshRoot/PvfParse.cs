using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

// Shared helpers for parsing Script.pvf text blocks (section values, integer lists, backtick strings).
public static class PvfParse
{
    public static string Section(string text, string tag)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var m = Regex.Match(text, "(?im)^\\[" + Regex.Escape(tag) + "\\]\\s*$");
        if (!m.Success) return "";
        string rest = text.Substring(m.Index + m.Length);
        var end = Regex.Match(rest, "(?im)^\\[/" + Regex.Escape(tag) + "\\]\\s*$");
        if (end.Success) return rest.Substring(0, end.Index);
        var next = Regex.Match(rest, "(?im)^\\[[^/\\]][^\\]]*\\]\\s*$");
        return next.Success ? rest.Substring(0, next.Index) : rest;
    }

    public static bool Has(string text, string tag) =>
        Regex.IsMatch(text, "(?im)^\\[" + Regex.Escape(tag) + "\\]\\s*$");

    public static string Value(string text, string tag)
    {
        string sec = Section(text, tag);
        foreach (var raw in sec.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 0) return line;
        }
        return "";
    }

    public static double[] Nums(string text)
    {
        var list = new List<double>();
        foreach (Match m in Regex.Matches(text ?? "", @"-?\d+(?:\.\d+)?"))
            if (double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) list.Add(v);
        return list.ToArray();
    }

    public static int[] Ints(string text) => Nums(text).Select(v => (int)v).ToArray();
    public static long[] Longs(string text) => Nums(text).Select(v => (long)v).ToArray();

    public static int Int(string text, string tag, int fallback = 0)
    {
        var n = Nums(Section(text, tag));
        return n.Length > 0 ? (int)n[0] : fallback;
    }

    public static long Long(string text, string tag, long fallback = 0)
    {
        var n = Nums(Section(text, tag));
        return n.Length > 0 ? (long)n[0] : fallback;
    }

    public static long[] Longs(string text, string tag) => Longs(Section(text, tag));
    public static int[] Ints(string text, string tag) => Ints(Section(text, tag));

    // Backtick-enclosed tokens in order (`a` `b`).
    public static string[] Tokens(string text)
    {
        var list = new List<string>();
        foreach (Match m in Regex.Matches(text ?? "", "`([^`]*)`")) list.Add(m.Groups[1].Value);
        return list.ToArray();
    }

    public static string? Token(string text, string tag) => Tokens(Section(text, tag)).FirstOrDefault();

    // First backtick token value without brackets, e.g. `[swordman]` -> swordman.
    public static string[] BracketTokens(string text)
    {
        return Tokens(text).Select(t => t.Trim().TrimStart('[').TrimEnd(']')).ToArray();
    }

    public static string FirstValue(string text, string tag)
    {
        string[] t = Tokens(Section(text, tag));
        if (t.Length > 0) return t[0];
        return Value(text, tag);
    }
}
