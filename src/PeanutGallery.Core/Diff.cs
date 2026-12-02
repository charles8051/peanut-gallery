using System;
using System.Collections.Generic;

namespace PeanutGallery.Core;

/// <summary>
/// One changed file in a unified diff. <see cref="Segment"/> is that file's raw diff
/// block (from its <c>diff --git</c> line to the next), so a filtered diff can be
/// rebuilt from a subset of files. <see cref="IsBinary"/> / <see cref="IsRenameOnly"/>
/// mark low-signal files the filter can drop.
/// </summary>
public sealed record DiffFile(
	string Path,
	int AddedLines,
	int RemovedLines,
	string Segment = "",
	bool IsBinary = false,
	bool IsRenameOnly = false)
{
	/// <summary>
	/// The path this file had before a rename, or null when it was not renamed. Read from git's
	/// <c>rename from</c> extended header rather than the <c>diff --git a/... b/...</c> line,
	/// which cannot be split reliably once a path contains a space.
	/// </summary>
	public string? RenamedFrom()
	{
		foreach (var line in Segment.Split('\n'))
		{
			// Extended headers sit between "diff --git" and the first file marker or hunk; a
			// content line that happens to read "rename from" is prefixed and cannot match here.
			if (line.StartsWith("--- ", StringComparison.Ordinal) || line.StartsWith("@@", StringComparison.Ordinal))
			{
				break;
			}

			if (line.StartsWith("rename from ", StringComparison.Ordinal))
			{
				return Diff.Unquote(line["rename from ".Length..].TrimEnd('\r'));
			}
		}

		return null;
	}

	/// <summary>
	/// The line spans this file's hunks touch on the NEW side, 1-based and inclusive, in the order
	/// the hunks appear. Parsed out of the <c>@@ -a,b +c,d @@</c> headers already inside
	/// <see cref="Segment"/>, so it costs no extra state: the segment is carried for filtering anyway.
	///
	/// <para>This is what lets <see cref="ContextBudget"/> send windows of a file rather than all of
	/// it. The NEW side is the side to read: context text is the file at the reviewed head, so its
	/// line numbers are post-image ones. A pure-deletion hunk (<c>+c,0</c>) has no post-image lines
	/// at all and is reported as the single line <c>c</c> - where the deleted code used to sit, and
	/// where the window around it should be centred.</para>
	///
	/// <para>Total, like <see cref="Diff.Parse"/>: an unparseable header is skipped, never thrown on.
	/// No readable header yields an empty list, which callers read as "nothing is known about where
	/// this file changed" and answer by falling back to the whole file.</para>
	/// </summary>
	public IReadOnlyList<LineRange> HunkRanges()
	{
		if (Segment.Length == 0)
		{
			return [];
		}

		var ranges = new List<LineRange>();
		foreach (var line in Segment.Split('\n'))
		{
			// Only a real hunk header starts at column zero with "@@"; a content line that quotes
			// "@@" carries a '+', '-', or ' ' prefix in a unified diff, so it cannot reach here.
			if (!line.StartsWith("@@", StringComparison.Ordinal))
			{
				continue;
			}

			var plus = line.IndexOf('+');
			if (plus < 0)
			{
				continue;
			}

			var rest = line[(plus + 1)..];
			var stop = rest.IndexOf(' ');
			var span = stop < 0 ? rest : rest[..stop];
			var comma = span.IndexOf(',');
			if (!int.TryParse(comma < 0 ? span : span[..comma], out var start))
			{
				continue;
			}

			var count = 1;
			if (comma >= 0 && !int.TryParse(span[(comma + 1)..], out count))
			{
				continue;
			}

			start = Math.Max(1, start);
			ranges.Add(new LineRange(start, count <= 0 ? start : start + count - 1));
		}

		return ranges;
	}
}

/// <summary>
/// A parsed unified ("git") diff. <see cref="Raw"/> is what gets handed to the model;
/// <see cref="Files"/> is a per-file index (with each file's raw segment) used for
/// summaries, routing, and filtering. Parsing is total: any input yields a
/// <see cref="Diff"/>, never an exception.
/// </summary>
public sealed record Diff(string Raw, IReadOnlyList<DiffFile> Files)
{
	public static Diff Empty { get; } = new(string.Empty, []);

	public bool IsEmpty => string.IsNullOrWhiteSpace(Raw);

	public static Diff Parse(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return Empty;
		}

		var lines = raw.Replace("\r\n", "\n").Split('\n');
		var files = new List<DiffFile>();

		List<string>? segment = null;
		string? headerPath = null;
		string? newPath = null;
		string? oldPath = null;
		string? destinationPath = null;
		var inHunk = false;
		var added = 0;
		var removed = 0;
		var binary = false;
		var rename = false;

		void Flush()
		{
			// The "diff --git" header is the last resort: git leaves spaces in it unquoted, so it is
			// ambiguous for a renamed path with a space. The marker and rename lines carry the whole
			// path (#97).
			var path = newPath ?? destinationPath ?? oldPath ?? headerPath;
			if (path is not null && segment is not null)
			{
				files.Add(new DiffFile(
					path, added, removed,
					string.Join("\n", segment),
					binary,
					rename && added == 0 && removed == 0));
			}
		}

		foreach (var line in lines)
		{
			if (line.StartsWith("diff --git ", StringComparison.Ordinal))
			{
				Flush();
				segment = [line];
				headerPath = ParseGitHeaderPath(line);
				newPath = null;
				oldPath = null;
				destinationPath = null;
				inHunk = false;
				added = 0;
				removed = 0;
				binary = false;
				rename = false;
				continue;
			}

			if (segment is null)
			{
				continue; // preamble before the first file header
			}

			segment.Add(line);

			if (line.StartsWith("@@", StringComparison.Ordinal))
			{
				inHunk = true; // hunk headers are not content lines
			}
			else if (!inHunk && line.StartsWith("+++ ", StringComparison.Ordinal))
			{
				newPath = MarkerPath(line[4..], "b/");
			}
			else if (!inHunk && line.StartsWith("--- ", StringComparison.Ordinal))
			{
				// Inside a hunk the same text is a removed line whose content starts "-- ".
				oldPath = MarkerPath(line[4..], "a/");
			}
			else if (!inHunk && line.StartsWith("rename from ", StringComparison.Ordinal))
			{
				rename = true;
			}
			else if (!inHunk && line.StartsWith("rename to ", StringComparison.Ordinal))
			{
				rename = true;
				destinationPath = Unquote(line["rename to ".Length..]);
			}
			else if (!inHunk && line.StartsWith("copy to ", StringComparison.Ordinal))
			{
				// A pure copy, like a pure rename, has no marker lines to read the path from.
				destinationPath = Unquote(line["copy to ".Length..]);
			}
			else if (line.StartsWith("Binary files ", StringComparison.Ordinal)
				|| line.StartsWith("GIT binary patch", StringComparison.Ordinal))
			{
				binary = true;
			}
			else if (line.StartsWith('+'))
			{
				added++;
			}
			else if (line.StartsWith('-'))
			{
				removed++;
			}
		}

		Flush();
		return new Diff(raw, files);
	}

	// "diff --git a/src/Foo.cs b/src/Foo.cs" -> "src/Foo.cs". Only a fallback, for a file with no
	// marker or rename line (a binary or mode-only change). When both sides name the same path,
	// which is every case but a rename, the header splits exactly in the middle even if the path
	// holds spaces; otherwise take the last token, prefer the "b/" side.
	private static string ParseGitHeaderPath(string header)
	{
		var rest = header["diff --git ".Length..];
		if (rest.StartsWith('"'))
		{
			var close = ClosingQuote(rest);
			if (close > 0 && close + 2 < rest.Length)
			{
				return MarkerPath(rest[(close + 2)..], "b/") ?? MarkerPath(rest[..(close + 1)], "a/") ?? rest;
			}
		}

		if ((rest.Length - 1) % 2 == 0 && rest.StartsWith("a/", StringComparison.Ordinal))
		{
			var half = (rest.Length - 1) / 2;
			var left = rest[..half];
			var right = rest[(half + 1)..];
			if (rest[half] == ' ' && right.StartsWith("b/", StringComparison.Ordinal) && left[2..] == right[2..])
			{
				return right[2..];
			}
		}

		var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		var b = parts.Length > 0 ? Unquote(parts[^1]) : rest;
		return b.StartsWith("b/", StringComparison.Ordinal) ? b[2..] : b;
	}

	// The path on a "--- " or "+++ " line, without its "a/" or "b/" prefix; null for /dev/null.
	// Git appends a tab to a marker whose path holds a space, quoted or not, and quotes a path with
	// unusual characters, so both are undone here. A tab inside a path is always escaped in the
	// quoted form, so a raw trailing tab is the delimiter.
	private static string? MarkerPath(string value, string prefix)
	{
		var raw = value.EndsWith('\t') ? value[..^1] : value;
		var path = Unquote(raw);
		if (path == "/dev/null")
		{
			return null;
		}

		return path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : path;
	}

	private static int ClosingQuote(string s)
	{
		for (var i = 1; i < s.Length; i++)
		{
			if (s[i] == '\\')
			{
				i++;
			}
			else if (s[i] == '"')
			{
				return i;
			}
		}

		return -1;
	}

	// Git's C-style quoting: "..." with backslash escapes (\\, \", \t, \n and three-digit octal
	// bytes), the bytes being UTF-8.
	// Anything not quoted, or malformed, comes back as it was.
	internal static string Unquote(string value)
	{
		if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
		{
			return value;
		}

		var bytes = new List<byte>(value.Length);
		var runStart = 1;
		for (var i = 1; i < value.Length - 1; i++)
		{
			if (value[i] != '\\')
			{
				continue;
			}

			// Encode an unescaped run whole, so a surrogate pair (an emoji, with quotePath off)
			// stays one character rather than two replacement bytes.
			bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(value[runStart..i]));
			runStart = i + 2;

			if (++i >= value.Length - 1)
			{
				return value;
			}

			var e = value[i];
			if (e is >= '0' and <= '7' && i + 2 < value.Length - 1
				&& value[i + 1] is >= '0' and <= '7' && value[i + 2] is >= '0' and <= '7')
			{
				bytes.Add((byte)(((e - '0') << 6) | ((value[i + 1] - '0') << 3) | (value[i + 2] - '0')));
				i += 2;
				runStart = i + 1;
				continue;
			}

			bytes.Add(e switch
			{
				'n' => (byte)'\n',
				't' => (byte)'\t',
				'r' => (byte)'\r',
				'a' => 7,
				'b' => 8,
				'f' => 12,
				'v' => 11,
				_ => (byte)e,
			});
		}

		bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(value[runStart..^1]));
		return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
	}
}
