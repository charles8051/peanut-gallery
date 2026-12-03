using System;
using System.Collections.Generic;
using System.Linq;

namespace PeanutGallery.Core;

/// <summary>
/// One decision's section: its heading line and everything under it, up to the next heading at the
/// same or a higher level or the next decision heading at any level. <see cref="SupersededBy"/> is
/// the target of the section's <c>Superseded-by:</c> line when that names a decision; a line naming
/// anything else still makes the section <see cref="IsSuperseded"/>, with nothing to follow.
/// </summary>
public sealed record DecisionSection(
	DecisionId Id, string Path, string Text, bool IsSuperseded = false, DecisionId? SupersededBy = null);

/// <summary>
/// A markdown document read as docket reads it, for the two things the review prompt needs: the
/// <c>id</c> its frontmatter declares, and its decision sections.
///
/// <para>Only a declared id counts. Docket also derives a provisional id from the path of a doc
/// with no frontmatter; that is not resolved here, so a doc without an <c>id</c> has no decisions.
/// The frontmatter reader takes the <c>id</c> scalar and nothing else - it is not a YAML
/// parser.</para>
///
/// <para>A decision is an ATX heading at level 2 to 4 that starts <c>Decision &lt;N&gt;</c>, with
/// the number ending the heading or followed by a separator (<c>—</c>, <c>–</c>, <c>-</c>,
/// <c>:</c>, <c>.</c>, <c>,</c>, <c>(</c>), so "Decision 23 is a layering inversion" declares
/// nothing. Lines inside fenced code are neither headings nor <c>Superseded-by:</c> lines. When a
/// number repeats, the first heading keeps it.</para>
///
/// <para>Pure and total: any text yields a document.</para>
/// </summary>
public sealed record DecisionDocument(string? Id, string Path, IReadOnlyList<DecisionSection> Decisions)
{
	private static readonly string[] Separators = ["—", "–", "-", ":", ".", ",", "("];

	public static DecisionDocument Parse(string path, string text)
	{
		// A UTF-8 byte order mark survives a raw byte decode (the contents API path) but not
		// File.ReadAllText, so without this the same doc would declare its id in the checkout and
		// no id at all on the base revision.
		if (text.StartsWith('\uFEFF'))
		{
			text = text[1..];
		}

		var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
		var (id, bodyStart) = Frontmatter(lines);
		if (id is null)
		{
			return new DecisionDocument(null, path, []);
		}

		// One pass to find the headings outside fenced code, so a `## Decision 1` in a code sample
		// is not a decision and a `#` comment in a fenced shell script is not a heading.
		var code = CodeLines(lines, bodyStart);
		var headings = new List<(int Line, int Level, int? Number)>();
		for (var i = bodyStart; i < lines.Length; i++)
		{
			if (!code[i] && Heading(lines[i]) is { } h)
			{
				headings.Add((i, h.Level, h.Level is >= 2 and <= 4 ? DecisionNumber(h.Title) : null));
			}
		}

		var sections = new List<DecisionSection>();
		var seen = new HashSet<int>();
		for (var k = 0; k < headings.Count; k++)
		{
			var (line, level, number) = headings[k];
			if (number is not { } n || !seen.Add(n))
			{
				continue;
			}

			var end = lines.Length;
			for (var j = k + 1; j < headings.Count; j++)
			{
				if (headings[j].Level <= level || headings[j].Number is not null)
				{
					end = headings[j].Line;
					break;
				}
			}

			var superseded = false;
			DecisionId? supersededBy = null;
			for (var i = line + 1; i < end; i++)
			{
				if (!code[i] && TrySuperseded(lines[i], out supersededBy))
				{
					superseded = true;
					break;
				}
			}

			var body = string.Join('\n', lines[line..end]).TrimEnd();
			sections.Add(new DecisionSection(new DecisionId(id, n), path, body, superseded, supersededBy));
		}

		return new DecisionDocument(id, path, sections);
	}

	/// <summary>
	/// The declared <c>id</c>, and the first line after the frontmatter. Frontmatter is a <c>---</c>
	/// first line and a closing <c>---</c> or <c>...</c>; the id is a top-level <c>id:</c> scalar,
	/// plain or quoted, with a trailing comment allowed. A value that is not a docket doc id is no id.
	/// </summary>
	internal static (string? Id, int BodyStart) Frontmatter(string[] lines)
	{
		if (lines.Length == 0 || lines[0].TrimEnd() != "---")
		{
			return (null, 0);
		}

		for (var i = 1; i < lines.Length; i++)
		{
			var trimmed = lines[i].TrimEnd();
			if (trimmed is "---" or "...")
			{
				for (var j = 1; j < i; j++)
				{
					if (lines[j].StartsWith("id:", StringComparison.Ordinal))
					{
						var value = Scalar(lines[j]["id:".Length..]);
						return (value is not null && DecisionId.IsDocId(value) ? value : null, i + 1);
					}
				}

				return (null, i + 1);
			}
		}

		// Never closed: not frontmatter, and the whole file is body.
		return (null, 0);
	}

	private static string? Scalar(string raw)
	{
		var value = raw.Trim();
		if (value.Length > 0 && value[0] is '"' or '\'')
		{
			var close = value.IndexOf(value[0], 1);
			return close < 0 ? null : value[1..close];
		}

		var comment = value.IndexOf(" #", StringComparison.Ordinal);
		return (comment < 0 ? value : value[..comment]).Trim();
	}

	/// <summary>Which lines sit inside a fenced code block, fences included.</summary>
	private static bool[] CodeLines(string[] lines, int start)
	{
		var code = new bool[lines.Length];
		char fence = '\0';
		var fenceLength = 0;
		for (var i = start; i < lines.Length; i++)
		{
			var line = lines[i];
			var indent = line.Length - line.TrimStart(' ').Length;
			var rest = indent <= 3 ? line[indent..] : string.Empty;
			if (fence == '\0')
			{
				var run = Run(rest);
				if (run >= 3 && (rest[0] == '~' || !rest[run..].Contains('`', StringComparison.Ordinal)))
				{
					fence = rest[0];
					fenceLength = run;
					code[i] = true;
				}

				continue;
			}

			code[i] = true;
			var closing = Run(rest);
			if (closing >= fenceLength && rest[0] == fence && rest[closing..].Trim().Length == 0)
			{
				fence = '\0';
			}
		}

		return code;
	}

	/// <summary>Length of the run of backticks or tildes at the start of <paramref name="text"/>.</summary>
	private static int Run(string text)
	{
		if (text.Length == 0 || text[0] is not ('`' or '~'))
		{
			return 0;
		}

		var n = 0;
		while (n < text.Length && text[n] == text[0])
		{
			n++;
		}

		return n;
	}

	/// <summary>An ATX heading's level and title, with any closing <c>#</c> run removed.</summary>
	private static (int Level, string Title)? Heading(string line)
	{
		var indent = line.Length - line.TrimStart(' ').Length;
		if (indent > 3)
		{
			return null;
		}

		var rest = line[indent..];
		var level = 0;
		while (level < rest.Length && rest[level] == '#')
		{
			level++;
		}

		if (level is < 1 or > 6 || (level < rest.Length && rest[level] is not (' ' or '\t')))
		{
			return null;
		}

		var title = rest[level..].Trim();
		var closing = title.TrimEnd('#');
		if (closing.Length == 0 || closing[^1] is ' ' or '\t')
		{
			title = closing.TrimEnd();
		}

		return (level, title);
	}

	/// <summary>The number a heading title declares, or null when it declares none.</summary>
	internal static int? DecisionNumber(string title)
	{
		// Emphasis around the title is rendered away by docket's markdown parser; strip the common
		// cases so `## **Decision 3**: x` is still a decision.
		title = title.Trim('*', '_', ' ');
		if (!title.StartsWith("Decision", StringComparison.Ordinal))
		{
			return null;
		}

		var rest = title["Decision".Length..];
		var spaces = rest.Length - rest.TrimStart().Length;
		if (spaces == 0)
		{
			return null;
		}

		rest = rest[spaces..];
		var digits = 0;
		while (digits < rest.Length && rest[digits] is >= '0' and <= '9')
		{
			digits++;
		}

		if (!DecisionId.IsDecisionNumber(rest[..digits]))
		{
			return null;
		}

		// Closing emphasis can sit between the number and the separator: `**Decision 3** — x`.
		var after = rest[digits..].TrimStart().TrimStart('*', '_').TrimStart();
		if (after.Length > 0 && !Separators.Any(s => after.StartsWith(s, StringComparison.Ordinal)))
		{
			return null;
		}

		return int.Parse(rest[..digits], System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// The decision a <c>Superseded-by:</c> line names, as a <c>[[&lt;doc-id&gt;/D&lt;n&gt;]]</c> reference or a
	/// bare <c>&lt;doc-id&gt;/D&lt;n&gt;</c>. Emphasis around the label is allowed, as docket allows it. False when the line
	/// is not a <c>Superseded-by:</c> line; a line that names something other than a decision still
	/// is one, with a null target.
	/// </summary>
	internal static bool TrySuperseded(string line, out DecisionId? target)
	{
		target = null;
		var trimmed = line.TrimStart().TrimStart('*', '_');
		const string Label = "Superseded-by:";
		if (!trimmed.StartsWith(Label, StringComparison.Ordinal))
		{
			return false;
		}

		var value = trimmed[Label.Length..].TrimStart('*', '_').Trim();
		if (value.Length == 0)
		{
			return false;
		}

		var open = value.IndexOf("[[", StringComparison.Ordinal);
		if (open >= 0)
		{
			var close = value.IndexOf("]]", open + 2, StringComparison.Ordinal);
			value = close < 0 ? value : value[(open + 2)..close];
		}

		target = DecisionId.TryParse(value);
		return true;
	}
}
