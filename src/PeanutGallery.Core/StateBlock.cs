using System;

namespace PeanutGallery.Core;

/// <summary>
/// Finds a hidden state block (<c>&lt;!-- pg-…:1:&lt;base64&gt; --&gt;</c>) only where the codecs'
/// <c>Embed</c> put it: on its own line, in the run of such lines that ends the comment body.
///
/// <para>A search anywhere in the body also finds a block that model-written text quotes. Review
/// text keeps <c>&lt;</c> unescaped inside code spans and fences (<see cref="ModelText"/>), so a
/// finding that quotes a diff containing a block puts that block in the body verbatim. The quote
/// never sits in the trailing run: the renderer's own lines follow it, and an inline code span is
/// never a whole line.</para>
/// </summary>
public static class StateBlock
{
	private const string BlockOpen = "<!-- pg-";
	private const string Close = " -->";

	/// <summary>
	/// The payload of the trailing block that starts with <paramref name="open"/>, or null when the
	/// body's trailing run of state blocks holds none.
	/// </summary>
	public static string? Trailing(string commentBody, string open)
	{
		var lines = commentBody.Split('\n');
		for (var i = lines.Length - 1; i >= 0; i--)
		{
			var line = lines[i].TrimEnd('\r');
			if (line.Trim().Length == 0)
			{
				continue;
			}

			if (!IsBlockLine(line))
			{
				return null;
			}

			if (line.StartsWith(open, StringComparison.Ordinal))
			{
				return line[open.Length..^Close.Length];
			}
		}

		return null;
	}

	private static bool IsBlockLine(string line) =>
		line.StartsWith(BlockOpen, StringComparison.Ordinal)
		&& line.EndsWith(Close, StringComparison.Ordinal)
		&& line.IndexOf("-->", StringComparison.Ordinal) == line.Length - 3;
}
