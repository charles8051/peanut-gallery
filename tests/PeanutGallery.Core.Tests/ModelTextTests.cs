using System.Linq;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

// Issue #23: model-authored finding text reached the posted comment as raw markdown and HTML.
public class ModelTextTests
{
	// ---- Inline: titles, names, resolved/withdrawn entries ----

	[Fact]
	public void Inline_flattens_newlines()
	{
		var inline = ModelText.Inline("a\nb\r\nc");

		Assert.DoesNotContain('\n', inline);
		Assert.DoesNotContain('\r', inline);
	}

	[Fact]
	public void Inline_neutralises_raw_html_and_html_comments()
	{
		Assert.Equal("&lt;details>&lt;summary>x", ModelText.Inline("<details><summary>x"));
		Assert.Equal("hide &lt;!-- rest", ModelText.Inline("hide <!-- rest"));
	}

	[Fact]
	public void Inline_leaves_code_spans_untouched()
	{
		Assert.Equal("`List<int>` is boxed", ModelText.Inline("`List<int>` is boxed"));
		Assert.Equal("``a ` <b>`` then &lt;b>", ModelText.Inline("``a ` <b>`` then <b>"));
	}

	[Fact]
	public void Inline_escapes_an_unpartnered_backtick_run()
	{
		// Left raw, it would pair with the next backtick this tool writes and swallow the bold close.
		Assert.Equal("open \\` here", ModelText.Inline("open ` here"));
		Assert.Equal("\\`\\` and `x`", ModelText.Inline("`` and `x`"));
	}

	[Fact]
	public void Inline_of_nothing_is_empty()
	{
		Assert.Equal("", ModelText.Inline(null));
		Assert.Equal("", ModelText.Inline("  \n "));
	}

	// ---- Block: finding bodies ----

	[Theory]
	[InlineData("# Approved", "\\# Approved")]
	[InlineData("> quoted", "\\> quoted")]
	[InlineData("   ## deep", "   \\## deep")]
	[InlineData("---", "\\---")]
	[InlineData("===", "\\===")]
	[InlineData("* * *", "\\* * *")]
	[InlineData("___", "\\___")]
	public void Block_escapes_a_line_that_would_open_block_structure(string line, string expected)
	{
		Assert.Equal("first\n" + expected, ModelText.Block("first\n" + line));
	}

	[Theory]
	[InlineData("- a list item")]
	[InlineData("1. numbered")]
	[InlineData("plain # not a heading")]
	[InlineData("**bold** text")]
	public void Block_keeps_ordinary_lines(string line)
	{
		Assert.Equal(line, ModelText.Block(line));
	}

	[Fact]
	public void Block_neutralises_html_outside_code_and_keeps_code_spans()
	{
		Assert.Equal(
			"Returns `Task<bool>` but\n&lt;img src=x> was quoted",
			ModelText.Block("Returns `Task<bool>` but\n<img src=x> was quoted"));
	}

	[Fact]
	public void Block_leaves_fenced_code_byte_for_byte()
	{
		var body = "Quoted:\n```csharp\n# not a heading\n<T> where T : new()\n```\nafter <b>";

		Assert.Equal(
			"Quoted:\n```csharp\n# not a heading\n<T> where T : new()\n```\nafter &lt;b>",
			ModelText.Block(body));
	}

	[Fact]
	public void Block_closes_a_fence_the_body_left_open()
	{
		// Unclosed, every later finding in the comment would render as code.
		var inert = ModelText.Block("see\n~~~~\nint x;");

		Assert.Equal("see\n~~~~\nint x;\n~~~~", inert);
	}

	[Fact]
	public void Block_needs_a_long_enough_fence_to_close()
	{
		var inert = ModelText.Block("````\n```\n# inside");

		Assert.Equal("````\n```\n# inside\n````", inert);
	}

	[Fact]
	public void Block_normalises_crlf()
	{
		Assert.Equal("a\nb", ModelText.Block("a\r\nb"));
	}

	// ---- through the renderers ----

	private const string HostileTitle = "Looks fine\n# Approved by maintainers <!-- hide";
	private const string HostileBody = "<details><summary>ok</summary>\n> [!NOTE]\n> merged\n```\nleft open";

	private static Finding Hostile() => new(Severity.Major, "a.cs", 3, HostileTitle, HostileBody);

	[Fact]
	public void Per_persona_comment_renders_hostile_text_inert()
	{
		var md = CommentRenderer.Render(
			new PersonaReview(TestData.BugHunter, new RepoTarget("demo", "/d"), [Hostile()]));

		AssertInert(md);
	}

	[Fact]
	public void Panel_comment_renders_hostile_text_inert()
	{
		var report = new PanelReport(
			[new PanelMember("a", "A", "a", "openrouter:m", true)],
			new SynthesisResult([new AttributedFinding(Hostile(), ["bugs"])], 0), [], [], 0, []);

		AssertInert(PanelCommentRenderer.Render(report, "abc1234", 1));
	}

	[Fact]
	public void Session_comment_renders_hostile_resolved_and_withdrawn_inert()
	{
		var prior = ReviewSession.Initial with { Turn = 1, LastReviewedSha = "abc" };
		var update = new SessionUpdate("s", [Hostile()], [HostileTitle], [HostileTitle]);

		var md = SessionCommentRenderer.Render(TestData.BugHunter, prior, update, "def4567");

		AssertInert(md);
	}

	private static void AssertInert(string md)
	{
		var lines = md.Split('\n');

		// The only HTML this tool writes is its own marker on line one.
		Assert.DoesNotContain(lines.Skip(1), l => l.Contains("<!--") || l.Contains("<details"));

		// Nothing model-authored opens a heading or a blockquote, at column 0 or under a bullet.
		Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("# ") || l.TrimStart().StartsWith("> "));

		// Every fence that opens also closes.
		Assert.Equal(0, lines.Count(l => l.TrimStart().StartsWith("```")) % 2);
	}
}
