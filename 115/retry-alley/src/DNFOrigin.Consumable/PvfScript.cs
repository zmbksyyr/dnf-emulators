using System.Text.RegularExpressions;

namespace DNFOrigin.Consumable;

/// <summary>One physical line of a .stk script, keeping its 1-based line number for evidence.</summary>
public sealed record PvfLine(int Line, string Text);

/// <summary>
/// A tag block inside a .stk script. PVF blocks are indentation scoped and a few of them
/// ([show special package open popup], [reusable disguise]) are never closed, so scope is
/// resolved by leading-tab depth instead of by [/tag] markers.
/// </summary>
public sealed class PvfSection
{
    public PvfSection(string tag, int line, int depth, IReadOnlyList<PvfLine> body, IReadOnlyList<PvfSection> children)
    {
        Tag = tag;
        Line = line;
        Depth = depth;
        Body = body;
        Children = children;
    }

    public string Tag { get; }
    public int Line { get; }
    public int Depth { get; }
    public IReadOnlyList<PvfLine> Body { get; }
    public IReadOnlyList<PvfSection> Children { get; }

    /// <summary>All tab separated tokens of the non-tag body lines, in order.</summary>
    public IReadOnlyList<string> Tokens()
    {
        var tokens = new List<string>();
        foreach (var line in Body)
        {
            foreach (var token in PvfScript.Split(line.Text))
            {
                tokens.Add(token);
            }
        }
        return tokens;
    }

    public PvfSection? Child(string tag) => Children.FirstOrDefault(c => c.Tag == tag);

    public override string ToString() => $"{Tag}@{Line}";
}

/// <summary>Read-only view over an .stk file: top level tags plus their indentation scoped bodies.</summary>
public sealed class PvfScript
{
    private static readonly Regex TagLine = new(@"^\s*\[(?<close>/)?(?<tag>[^\[\]]+)\]\s*$", RegexOptions.Compiled);

    private PvfScript(string path, string text, IReadOnlyList<string> lines, IReadOnlyList<PvfSection> top)
    {
        Path = path;
        Text = text;
        Lines = lines;
        Top = top;
    }

    public string Path { get; }
    public string Text { get; }
    public IReadOnlyList<string> Lines { get; }
    public IReadOnlyList<PvfSection> Top { get; }

    public static PvfScript Parse(string path, string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var top = Build(lines, 0, lines.Length, 0);
        return new PvfScript(path, text, lines, top);
    }

    /// <summary>Parses every block whose indent equals <paramref name="depth"/> inside [from,to).</summary>
    private static List<PvfSection> Build(IReadOnlyList<string> lines, int from, int to, int depth)
    {
        var sections = new List<PvfSection>();
        var i = from;
        while (i < to)
        {
            var raw = lines[i];
            var indent = Indent(raw);
            var match = TagLine.Match(raw);
            if (match.Success && match.Groups["close"].Value.Length == 0 && indent == depth)
            {
                var tag = match.Groups["tag"].Value.Trim();
                var bodyStart = i + 1;
                var j = bodyStart;
                var body = new List<PvfLine>();
                var children = new List<PvfSection>();
                while (j < to)
                {
                    var innerIndent = Indent(lines[j]);
                    if (innerIndent <= depth)
                    {
                        break;
                    }
                    var inner = TagLine.Match(lines[j]);
                    if (inner.Success && inner.Groups["close"].Value.Length == 0 && innerIndent == depth + 1)
                    {
                        // Nested block: recurse from here and let the child consume its own body.
                        var childStart = j;
                        var childEnd = j + 1;
                        while (childEnd < to && Indent(lines[childEnd]) > depth + 1)
                        {
                            childEnd++;
                        }
                        children.AddRange(Build(lines, childStart, childEnd, depth + 1));
                        j = childEnd;
                        continue;
                    }
                    if (!inner.Success || inner.Groups["close"].Value.Length == 0)
                    {
                        body.Add(new PvfLine(j + 1, lines[j]));
                    }
                    j++;
                }
                sections.Add(new PvfSection("[" + tag + "]", i + 1, depth, body, children));
                i = j;
                continue;
            }
            i++;
        }
        return sections;
    }

    private static int Indent(string line)
    {
        var n = 0;
        while (n < line.Length && (line[n] == '\t' || line[n] == ' '))
        {
            n += line[n] == '\t' ? 1 : 1;
        }
        return n;
    }

    internal static IEnumerable<string> Split(string line)
    {
        foreach (var token in line.Split('\t'))
        {
            var trimmed = token.Trim();
            if (trimmed.Length != 0)
            {
                yield return trimmed;
            }
        }
    }

    public bool Has(string tag) => Top.Any(s => s.Tag == tag);

    public PvfSection? First(string tag) => Top.FirstOrDefault(s => s.Tag == tag);

    public IReadOnlyList<string> Tokens(string tag) => First(tag)?.Tokens() ?? Array.Empty<string>();

    /// <summary>Value of the type selector line, e.g. "[booster]". Backticks and pool-reference wrappers are stripped.</summary>
    public string? TypeValue()
    {
        var section = First("[stackable type]");
        if (section is null)
        {
            return null;
        }
        foreach (var line in section.Body)
        {
            foreach (var token in Split(line.Text))
            {
                var value = PvfValue.Normalize(token);
                if (value.Length > 2 && value[0] == '[' && value[^1] == ']' && !value.StartsWith("[/", StringComparison.Ordinal))
                {
                    return value;
                }
            }
        }
        return null;
    }

    /// <summary>First plain integer of a single-line section (e.g. [minimum level], [cool time]).</summary>
    public int? Int(string tag)
    {
        foreach (var token in Tokens(tag))
        {
            if (int.TryParse(PvfValue.Normalize(token), out var value))
            {
                return value;
            }
        }
        return null;
    }
}

/// <summary>
/// Token normalisation shared by every reader. The server hands us a compiled token stream, where a
/// quoted string arrives as <c>`text`</c> and a pooled string as <c>{8=`text`}</c>; the fixtures use the
/// first form only. Normalising both keeps one parser for both sources.
/// </summary>
public static class PvfValue
{
    public static string Normalize(string token)
    {
        var value = token.Trim();
        if (value.Length >= 4 && value[0] == '{')
        {
            var marker = value.IndexOf("=`", StringComparison.Ordinal);
            if (marker > 0 && value.EndsWith("`}", StringComparison.Ordinal))
            {
                value = value[(marker + 2)..^2];
            }
        }
        if (value.Length >= 2 && value[0] == '`' && value[^1] == '`')
        {
            value = value[1..^1];
        }
        return value;
    }
}
