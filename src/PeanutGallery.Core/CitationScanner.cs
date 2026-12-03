using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PeanutGallery.Core;

/// <summary>
/// A docket decision id, <c>&lt;doc-id&gt;/D&lt;n&gt;</c>: a lowercase kebab-case document id and
/// a decision number from 0 to 999999. Ordered by document id (ordinal), then by number, so the
/// same citations always render in the same order and D2 sorts before D10.
/// </summary>
public sealed record DecisionId(string DocId, int Number) : IComparable<DecisionId>
{
	public override string ToString() => DocId + "/D" + Number.ToString(CultureInfo.InvariantCulture);

	public int CompareTo(DecisionId? other)
	{
		if (other is null)
		{
			return 1;
		}

		var byDoc = string.CompareOrdinal(DocId, other.DocId);
		return byDoc != 0 ? byDoc : Number.CompareTo(other.Number);
	}

	/// <summary>
	/// Parses <c>doc/D3</c>, surrounding whitespace allowed. Null for anything else, a bare
	/// document reference included: only a decision can be attached.
	/// </summary>
	public static DecisionId? TryParse(string? text)
	{
		if (text is null)
		{
			return null;
		}

		var target = text.Trim();
		var slash = target.IndexOf("/D", StringComparison.Ordinal);
		if (slash < 0)
		{
			return null;
		}

		var doc = target[..slash];
		var digits = target[(slash + 2)..];
		if (!IsDocId(doc) || !IsDecisionNumber(digits))
		{
			return null;
		}

		return new DecisionId(doc, int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture));
	}

	/// <summary>Lowercase kebab-case in ASCII: hyphens separate non-empty segments.</summary>
	public static bool IsDocId(string id)
	{
		if (id.Length == 0 || id[0] == '-' || id[^1] == '-')
		{
			return false;
		}

		for (var i = 0; i < id.Length; i++)
		{
			var c = id[i];
			if (c == '-')
			{
				if (id[i - 1] == '-')
				{
					return false;
				}
			}
			else if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9')))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>0 to 999999 in ASCII digits with no leading zero, as docket requires.</summary>
	internal static bool IsDecisionNumber(string digits) =>
		digits.Length is >= 1 and <= 6
		&& digits.All(c => c is >= '0' and <= '9')
		&& (digits.Length == 1 || digits[0] != '0');
}

/// <summary>
/// Finds the decisions a turn's code cites, following docket's citation rules: a <c>[[&lt;doc-id&gt;/D&lt;n&gt;]]</c>
/// after the first comment marker on its line (<c>//</c>, <c>/*</c>, <c>#</c>, <c>--</c>,
/// <c>&lt;!--</c>), or on a line that starts with <c>*</c>, as inside a block comment. A marker inside
/// a string quoted with <c>"</c>, <c>'</c> or a backtick does not count, and a quote that never
/// closes hides the rest of its line. Document-level references are ignored, and so are
/// <c>.md</c> files, which docket treats as docs rather than code.
///
/// <para>Scanned from what the turn sends - the filtered, possibly shrunk diff and the context
/// that survived the budget, limited to <see cref="ContextBudget.WindowPadLines"/> of each hunk
/// even in a file sent whole - so a reduced request also reduces the decisions block.
/// Removed lines are read too: a change that deletes a citation still gets the decision.</para>
///
/// <para>Pure. The result is ordered and distinct.</para>
/// </summary>
public static class CitationScanner
{
	private static readonly string[] Markers = ["//", "/*", "#", "--", "<!--"];

	/// <summary>Every decision cited in the diff's content lines and the kept context text.</summary>
	public static IReadOnlyList<DecisionId> Scan(Diff diff, ContextSelection? context = null)
	{
		var found = new SortedSet<DecisionId>();

		// Re-parsed from Raw, because Raw is exactly what the model receives: a diff trimmed to a
		// byte budget keeps its file index but not every byte of every segment.
		foreach (var file in Diff.Parse(diff.Raw).Files)
		{
			if (!IsDoc(file.Path))
			{
				found.UnionWith(ScanText(HunkContent(file.Segment)));
			}
		}

		// Only within the window padding of a hunk, even where the whole file was sent: a citation
		// three hundred lines from the change is about other code, and would spend the block's
		// budget, filled in id order, ahead of the decisions the change actually touches.
		foreach (var file in context?.Kept ?? [])
		{
			if (!IsDoc(file.Path))
			{
				found.UnionWith(ScanText(ContextBudget.NearHunks(file, diff)));
			}
		}

		return [.. found];
	}

	/// <summary>The decisions cited in one source text, in the order they appear.</summary>
	public static IReadOnlyList<DecisionId> ScanText(string text)
	{
		// A NUL means a binary file, which has no comments to read.
		if (text.Contains('\0', StringComparison.Ordinal))
		{
			return [];
		}

		var ids = new List<DecisionId>();
		// A lone CR ends a line too, as it does for docket.
		foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r'))
		{
			var start = CommentStart(line);
			if (start < 0)
			{
				continue;
			}

			// docket's `\[\[([^\[\]]+)\]\]`, matched left to right without overlap: `[[`, a run with
			// no bracket in it, then `]]`. A failed start moves on by one, so a reference written with
			// three opening brackets, `[[[` then `<doc-id>/D<n>]]`, is still found one character in.
			var at = start;
			while ((at = line.IndexOf("[[", at, StringComparison.Ordinal)) >= 0)
			{
				var end = at + 2;
				while (end < line.Length && line[end] is not ('[' or ']'))
				{
					end++;
				}

				if (end > at + 2 && line.AsSpan(end).StartsWith("]]", StringComparison.Ordinal))
				{
					if (DecisionId.TryParse(line[(at + 2)..end]) is { } id)
					{
						ids.Add(id);
					}

					at = end + 2;
				}
				else
				{
					at++;
				}
			}
		}

		return ids;
	}

	private static bool IsDoc(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// The content lines of one file's diff block, with their <c>+</c>, <c>-</c> or space prefix
	/// removed. Everything before the first hunk header is git's own header, and the
	/// <c>\ No newline</c> marker is not content.
	/// </summary>
	private static string HunkContent(string segment)
	{
		var lines = new List<string>();
		var inHunk = false;
		foreach (var line in segment.Split('\n'))
		{
			if (line.StartsWith("@@", StringComparison.Ordinal))
			{
				inHunk = true;
				continue;
			}

			if (inHunk && line.Length > 0 && line[0] is '+' or '-' or ' ')
			{
				lines.Add(line[1..]);
			}
		}

		return string.Join('\n', lines);
	}

	/// <summary>Where the comment on <paramref name="line"/> starts, or -1 when it has none.</summary>
	private static int CommentStart(string line)
	{
		var trimmed = line.TrimStart();
		if (trimmed.StartsWith('*'))
		{
			return line.Length - trimmed.Length;
		}

		char? quote = null;
		for (var i = 0; i < line.Length; i++)
		{
			if (quote is { } q)
			{
				if (line[i] == '\\')
				{
					i++;
				}
				else if (line[i] == q)
				{
					quote = null;
				}

				continue;
			}

			if (line[i] is '"' or '\'' or '`')
			{
				quote = line[i];
			}
			else if (Markers.Any(m => line.AsSpan(i).StartsWith(m, StringComparison.Ordinal)))
			{
				return i;
			}
		}

		return -1;
	}
}
