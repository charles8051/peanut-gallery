using System;
using System.Collections.Generic;
using System.Text;

namespace PeanutGallery.Core;

/// <summary>
/// Model-authored text made inert before it is interpolated into a comment this tool posts.
///
/// <para>Finding text is written by a model summarising a diff that belongs to whoever opened the
/// PR, and reviewers are told to quote the code they cite. Interpolated raw, a quote can open an
/// HTML element or a comment that swallows the rest of the review, start a heading or a
/// blockquote, or leave a fence open so every later finding renders as code. The reader cannot
/// tell that structure from structure this tool wrote.</para>
///
/// <para>The policy keeps what reviewers legitimately write, which is code. Text inside a code span
/// or a fenced block is left alone: escaping <c>&lt;</c> there would render a literal
/// <c>&amp;lt;</c> in every generic type a finding quotes. Outside code, <c>&lt;</c> becomes
/// <c>&amp;lt;</c> (so no raw HTML, no HTML comment), a line that would open a heading, blockquote,
/// setext underline, thematic break or table has that marker backslash-escaped, a backtick run with
/// no partner is escaped so it cannot pair with a backtick this tool wrote, a link that is more than
/// a plain destination is written as text, and a fence the text leaves open is closed.</para>
///
/// <para>What counts as code is decided without knowing the block structure around it. A code span
/// must open and close on one line and cannot open against a bare URL, and a fence is moved to
/// column zero, where no list item can hold it.</para>
/// </summary>
public static class ModelText
{
	/// <summary>
	/// For a single-line construct (a title in <c>- **…**</c>, a name in a list): flattened with
	/// <see cref="CommentRenderer.OneLine"/>, then made inert.
	/// </summary>
	public static string Inline(string? text) => InertInline(CommentRenderer.OneLine(text));

	/// <summary>
	/// For a multi-line body. Line breaks are kept (normalised to LF) so the caller can re-indent
	/// every line under its bullet; fenced blocks lose only their indentation and are closed if left
	/// open.
	/// </summary>
	public static string Block(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return string.Empty;
		}

		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		var output = new List<string>(lines.Length + 1);
		Fence? open = null;
		var openedAt = 0;
		var longestInside = 0;

		foreach (var raw in lines)
		{
			var line = ExpandIndent(raw);
			if (open is { } fence)
			{
				if (fence.ClosedBy(line))
				{
					// Parsers differ on which whitespace may follow a closing run, so none is kept.
					output.Add(fence.Outdent(line).TrimEnd());
					Lengthen(output, openedAt, output.Count - 1, fence, longestInside);
					open = null;
				}
				else
				{
					// A run indented too far to close is content, and may look closer once moved.
					longestInside = Math.Max(longestInside, fence.RunOn(line));

					// Code keeps the tabs it was written with.
					output.Add(fence.Outdent(raw));
				}

				continue;
			}

			if (Fence.Opening(line) is { } opening)
			{
				openedAt = output.Count;
				longestInside = 0;
				output.Add(line[opening.Indent..]);
				open = opening;
				continue;
			}

			// Prose is made inert one line at a time. Whether two lines share a paragraph depends on
			// block structure, so a backtick never pairs with one on another line.
			output.Add(EscapeBlockStart(InertInline(line)));
		}

		if (open is { } unclosed)
		{
			output.Add(new string(unclosed.Char, unclosed.Length));
			Lengthen(output, openedAt, output.Count - 1, unclosed, longestInside);
		}

		return string.Join("\n", output).TrimEnd();
	}

	// What a leading tab is worth depends on the column it lands on, and the caller re-indents these
	// lines. Spaces mean the same thing wherever the line is put.
	private static string ExpandIndent(string line)
	{
		var i = 0;
		var width = 0;
		while (i < line.Length && line[i] is ' ' or '\t')
		{
			width += line[i] == '\t' ? 4 - (width % 4) : 1;
			i++;
		}

		return new string(' ', width) + line[i..];
	}

	// Makes both ends of a fence longer than any run inside it, so that no content line can close it
	// however it is indented.
	private static void Lengthen(List<string> output, int open, int close, Fence fence, int inside)
	{
		if (inside < fence.Length)
		{
			return;
		}

		var run = new string(fence.Char, inside + 1);
		output[open] = run + output[open][fence.Length..];
		output[close] = run;
	}

	private static int Indentation(string line) => line.Length - line.TrimStart(' ').Length;

	private static string EscapeBlockStart(string line)
	{
		if (IsTableDelimiter(line))
		{
			var first = line.Length - line.TrimStart().Length;
			return line[..first] + "\\" + line[first..];
		}

		var i = 0;
		while (i < line.Length && line[i] == ' ')
		{
			i++;
		}

		if (i >= line.Length || i > 3)
		{
			return line;
		}

		var c = line[i];
		var opensBlock = c is '#' or '>' || IsRuleOrUnderline(line, i);
		return opensBlock ? line[..i] + "\\" + line[i..] : line;
	}

	// The row under a table header. A table splits its cells before it finds code spans, so model
	// text gets no tables. Any indentation and quote markers are allowed for: under a list item, a
	// row indented four or more spaces is still a table. The cost is a visible backslash when such a
	// line was indented code instead.
	private static bool IsTableDelimiter(string line)
	{
		var dash = false;
		var divider = false;
		foreach (var c in line)
		{
			if (c == '-')
			{
				dash = true;
			}
			else if (c is '|' or ':')
			{
				divider = true;
			}
			else if (c != '>' && !char.IsWhiteSpace(c))
			{
				return false;
			}
		}

		return dash && divider;
	}

	// A setext underline is any run of '=' or '-'; a thematic break is three or more of '-', '*' or
	// '_'. Spaces may sit between the characters and nothing else may.
	private static bool IsRuleOrUnderline(string line, int start)
	{
		var c = line[start];
		if (c is not ('-' or '=' or '*' or '_'))
		{
			return false;
		}

		var count = 0;
		for (var i = start; i < line.Length; i++)
		{
			if (line[i] == c)
			{
				count++;
			}
			else if (line[i] is not (' ' or '\t'))
			{
				return false;
			}
		}

		return c is '-' or '=' || count >= 3;
	}

	// One line. Outside code spans: '<' becomes an entity, an unpartnered backtick run is escaped,
	// and "](" stays a link only before a plain destination. Inside a code span nothing changes. A
	// span is a backtick run closed by the next run of the same length.
	private static string InertInline(string text)
	{
		if (text.Length == 0)
		{
			return text;
		}

		var sb = new StringBuilder(text.Length);
		var urls = new BareUrlScan();
		var i = 0;
		while (i < text.Length)
		{
			var c = text[i];
			if (c == '`')
			{
				var run = RunLength(text, i);
				// A bare URL is read as a link up to the next space, backticks included.
				var close = urls.Covers(text, i) ? -1 : FindClosingRun(text, i + run, run);
				if (close >= 0)
				{
					sb.Append(text, i, close + run - i);
					i = close + run;
					urls.Skip(i);
				}
				else
				{
					for (var k = 0; k < run; k++)
					{
						sb.Append("\\`");
					}

					i += run;
				}

				continue;
			}

			if (c == '\\' && i + 1 < text.Length && char.IsAscii(text[i + 1])
				&& (char.IsPunctuation(text[i + 1]) || char.IsSymbol(text[i + 1])))
			{
				// Already escaped by the author: keep the pair, so the second character is not re-read.
				// Some parsers will not open a span straight after an escaped backtick, so that one is
				// written as an entity.
				var next = text[i + 1];
				if (next == '<')
				{
					sb.Append("&lt;");
				}
				else if (next == '`' && i + 2 < text.Length && text[i + 2] == '`')
				{
					sb.Append("&#96;");
				}
				else
				{
					sb.Append(c).Append(next);
				}

				i += 2;
				continue;
			}

			if (c == ']' && i + 1 < text.Length && text[i + 1] == '(')
			{
				// A destination or title is read before any backtick inside it can open a span.
				var end = PlainDestinationEnd(text, i + 2);
				if (end >= 0)
				{
					sb.Append(text, i, end + 1 - i);
					i = end + 1;
				}
				else
				{
					sb.Append("]\\(");
					i += 2;
				}

				continue;
			}

			if (c == '<')
			{
				sb.Append("&lt;");
			}
			else
			{
				sb.Append(c);
			}

			i++;
		}

		return sb.ToString();
	}

	// Whether the unbroken text before a position holds the start of a bare URL. Positions are asked
	// about in increasing order, so a line is read once however many backtick runs it holds.
	private struct BareUrlScan
	{
		private int _read;
		private bool _found;

		// Passes over a code span: a URL written inside one is not a link.
		public void Skip(int end) => _read = end;

		public bool Covers(string text, int end)
		{
			for (; _read < end; _read++)
			{
				if (text[_read] is ' ' or '\t')
				{
					_found = false;
					continue;
				}

				var sofar = text.AsSpan(0, _read + 1);
				_found |= sofar.EndsWith("://", StringComparison.Ordinal)
					|| sofar.EndsWith("www.", StringComparison.OrdinalIgnoreCase);
			}

			return _found;
		}
	}

	// The index of the ')' ending a destination with no title, nesting, escape, '<' or backtick.
	private static int PlainDestinationEnd(string text, int from)
	{
		for (var i = from; i < text.Length; i++)
		{
			var c = text[i];
			if (c == ')')
			{
				return i;
			}

			if (c is '(' or '<' or '`' or '\\' || char.IsWhiteSpace(c))
			{
				return -1;
			}
		}

		return -1;
	}

	private static int RunLength(string text, int start)
	{
		var end = start;
		while (end < text.Length && text[end] == '`')
		{
			end++;
		}

		return end - start;
	}

	private static int FindClosingRun(string text, int from, int length)
	{
		var i = from;
		while (i < text.Length)
		{
			if (text[i] != '`')
			{
				i++;
				continue;
			}

			var run = RunLength(text, i);
			if (run == length)
			{
				return i;
			}

			i += run;
		}

		return -1;
	}

	private readonly record struct Fence(char Char, int Length, int Indent)
	{
		// Any number of spaces, then three or more of '`' or '~'. A backtick fence's info string may
		// not contain a backtick, or the line is an inline code span instead. Four or more spaces can
		// be a fence under a list item or a literal marker in indented code. It is read as a fence:
		// the first keeps its code, and the second loses only the marker lines.
		public static Fence? Opening(string line)
		{
			var i = 0;
			while (i < line.Length && line[i] == ' ')
			{
				i++;
			}

			if (i >= line.Length || line[i] is not ('`' or '~'))
			{
				return null;
			}

			var c = line[i];
			var start = i;
			while (i < line.Length && line[i] == c)
			{
				i++;
			}

			var length = i - start;
			if (length < 3 || (c == '`' && line.IndexOf('`', i) >= 0))
			{
				return null;
			}

			return new Fence(c, length, start);
		}

		// A line of this fence, less as many columns of indentation as the opening line had. A tab
		// that straddles the cut leaves its remaining columns as spaces.
		public string Outdent(string line)
		{
			var i = 0;
			var width = 0;
			while (i < line.Length && width < Indent && line[i] is ' ' or '\t')
			{
				width += line[i] == '\t' ? 4 - (width % 4) : 1;
				i++;
			}

			return new string(' ', Math.Max(0, width - Indent)) + line[i..];
		}

		// A closing run closes from up to three spaces in, or from as far in as the opening line
		// when that sat deeper.
		public bool ClosedBy(string line) => RunOn(line) > 0 && Indentation(line) <= Math.Max(3, Indent);

		// The length of the run, when the line is nothing but a run long enough to close this fence,
		// wherever it sits; otherwise zero.
		public int RunOn(string line)
		{
			var trimmed = line.TrimStart(' ');
			var run = 0;
			while (run < trimmed.Length && trimmed[run] == Char)
			{
				run++;
			}

			return run >= Length && trimmed[run..].Trim().Length == 0 ? run : 0;
		}
	}
}
