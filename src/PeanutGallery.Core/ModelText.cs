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
/// or a fenced block is left byte-for-byte alone: escaping <c>&lt;</c> there would render a literal
/// <c>&amp;lt;</c> in every generic type a finding quotes. Outside code, <c>&lt;</c> becomes
/// <c>&amp;lt;</c> (so no raw HTML, no HTML comment), a line that would open a heading, blockquote,
/// setext underline or thematic break has that marker backslash-escaped, a backtick run with no
/// partner is escaped so it cannot pair with a backtick this tool wrote, and a fence the text
/// leaves open is closed.</para>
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
	/// every line under its bullet; fenced blocks pass through untouched and are closed if left open.
	/// </summary>
	public static string Block(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return string.Empty;
		}

		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		var output = new List<string>(lines.Length + 1);
		var prose = new List<string>();
		Fence? open = null;

		foreach (var line in lines)
		{
			if (open is { } fence)
			{
				output.Add(line);
				if (fence.ClosedBy(line))
				{
					open = null;
				}

				continue;
			}

			if (Fence.Opening(line) is { } opening)
			{
				FlushProse(prose, output);
				output.Add(line);
				open = opening;
				continue;
			}

			prose.Add(line);
		}

		FlushProse(prose, output);
		if (open is { } unclosed)
		{
			output.Add(new string(unclosed.Char, unclosed.Length));
		}

		return string.Join("\n", output).TrimEnd();
	}

	// A run of prose lines between fences. Code spans may cross line breaks inside a paragraph, so
	// they are found over the run as a whole; block markers are decided per line, because block
	// structure is parsed before inline structure and a backtick cannot shelter a leading '#'.
	private static void FlushProse(List<string> prose, List<string> output)
	{
		if (prose.Count == 0)
		{
			return;
		}

		var inert = InertInline(string.Join("\n", prose)).Split('\n');
		foreach (var line in inert)
		{
			output.Add(EscapeBlockStart(line));
		}

		prose.Clear();
	}

	private static string EscapeBlockStart(string line)
	{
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

	// Outside code spans: '<' becomes an entity, and an unpartnered backtick run is escaped. Inside
	// a code span nothing changes. A span is a backtick run closed by the next run of the same length.
	private static string InertInline(string text)
	{
		if (text.Length == 0)
		{
			return text;
		}

		var sb = new StringBuilder(text.Length);
		var i = 0;
		while (i < text.Length)
		{
			var c = text[i];
			if (c == '`')
			{
				var run = RunLength(text, i);
				var close = FindClosingRun(text, i + run, run);
				if (close >= 0)
				{
					sb.Append(text, i, close + run - i);
					i = close + run;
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

			if (c == '\\' && i + 1 < text.Length && text[i + 1] == '`')
			{
				// Already escaped by the author: keep the pair, so the backtick is not re-read as a run.
				sb.Append("\\`");
				i += 2;
				continue;
			}

			sb.Append(c == '<' ? "&lt;" : c.ToString());
			i++;
		}

		return sb.ToString();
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

	private readonly record struct Fence(char Char, int Length)
	{
		// Up to three spaces, then three or more of '`' or '~'. A backtick fence's info string may
		// not contain a backtick, or the line is an inline code span instead.
		public static Fence? Opening(string line)
		{
			var i = 0;
			while (i < line.Length && i < 4 && line[i] == ' ')
			{
				i++;
			}

			if (i > 3 || i >= line.Length || line[i] is not ('`' or '~'))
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

			return new Fence(c, length);
		}

		public bool ClosedBy(string line)
		{
			var trimmed = line.TrimStart(' ');
			if (line.Length - trimmed.Length > 3)
			{
				return false;
			}

			var run = 0;
			while (run < trimmed.Length && trimmed[run] == Char)
			{
				run++;
			}

			return run >= Length && trimmed[run..].Trim().Length == 0;
		}
	}
}
