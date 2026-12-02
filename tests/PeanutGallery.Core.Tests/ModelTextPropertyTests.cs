using System.Linq;
using CsCheck;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

// ModelText checked against a Markdown parser: whatever the model wrote, the parsed comment holds
// no raw HTML and the Markdown that follows the text keeps its own structure.
public class ModelTextPropertyTests
{
	private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseAutoLinks().Build();

	private static readonly Gen<string> Token = Gen.OneOfConst(
		"`", "``", "```", "````", "~~~", "<", "<!--", "-->", "<details>", "</details>", "<b>",
		"<script>", "<pre>", "<?", "<!X", "<![CDATA[", "<http://a>", "a", "b", " ", "  ", "    ", "\t",
		"\u00a0", "\\", "|", "-", "---", ":", "=", "*", "_", "#", "# ", "> ", "- ", "* ", "1. ",
		"www.a.com/", "http://", "[", "]", "(", ")", "](", "![", "\"", "'", "&", ";", "\n", "\n", "\n", "\n\n", "\r\n", "\r");

	private static readonly Gen<string> ModelOutput = Token.Array[0, 30].Select(string.Concat);

	[Theory]
	[InlineData("a ` b\n\n<!-- x\n\nc ` d")]
	[InlineData("a `\n<!-- x\n` b")]
	[InlineData("a ` b\r\n\r\n<details>\r\n\r\nc ` d")]
	[InlineData("- item `\n- <b> `")]
	[InlineData("- item\n  ```\n<!-- x\n```")]
	[InlineData("- ~~~\n  ```\n  ~~~\n<!-- x\n```")]
	[InlineData("```\n```\u00a0\n<!-- x\n```\n<!-- x")]
	[InlineData("\\\\` ` <b> `")]
	[InlineData("\\```<b>``")]
	[InlineData("| a |\n|---|\n| ` | <b> ` |")]
	[InlineData("[x](a`b) <!-- `")]
	[InlineData("www.a.com/`<b>`")]
	[InlineData("```\n\t```\n<!-- x\n```\n<!-- x")]
	public void Block_parses_without_raw_html(string text) => AssertContained(text);

	// GFM splits a table row into cells before it finds code spans. Markdig does not, so this is
	// asserted on the output.
	[Theory]
	[InlineData("|---|---|", "\\|---|---|")]
	[InlineData("    |---|---|", "    \\|---|---|")]
	[InlineData("  > :--", "  \\> :--")]
	public void Block_escapes_a_table_delimiter_row_at_any_indentation(string row, string expected)
	{
		Assert.Equal("10. x\n\n    a | b\n" + expected, ModelText.Block("10. x\n\n    a | b\n" + row));
	}

	[Fact]
	public void Block_keeps_code_fenced_under_a_deeply_indented_list_item()
	{
		Assert.Equal(
			"10. step\n```cs\nList<T> x;\n```",
			ModelText.Block("10. step\n    ```cs\n    List<T> x;\n    ```"));
	}

	[Theory]
	[InlineData("see [the docs](https://example.com/a) and `List<T>`")]
	[InlineData("a | b is `x || y<z>`")]
	[InlineData("Compare `http://`/`https://`.")]
	[InlineData("`www.`+`List<T>`")]
	[InlineData("```cs\n  indented<T>\n```")]
	public void Block_keeps_code_and_plain_links(string text) => Assert.Equal(text, ModelText.Block(text));

	[Fact]
	public void Block_moves_an_indented_fence_to_column_zero()
	{
		Assert.Equal(
			"- item\n```\nx\n  y\n```",
			ModelText.Block("- item\n  ```\n  x\n    y\n  ```"));
	}

	[Theory]
	[InlineData("```make\nall:\n\t@echo hi\n```", "```make\nall:\n\t@echo hi\n```")]
	[InlineData("  ```make\n  all:\n  \t@echo hi\n  ```", "```make\nall:\n\t@echo hi\n```")]
	[InlineData("  ~~~\n    ~~~\n  List<T> x;\n  ~~~", "~~~~\n  ~~~\nList<T> x;\n~~~~")]
	[InlineData("```\n    ```\n<T>\n```", "````\n    ```\n<T>\n````")]
	[InlineData("```cs\n\t````\n<T>", "`````cs\n\t````\n<T>\n`````")]
	public void Block_keeps_fenced_code_content(string text, string expected) =>
		Assert.Equal(expected, ModelText.Block(text));

	[Fact]
	public void Block_never_yields_raw_html_or_swallows_what_follows() =>
		ModelOutput.Sample(AssertContained, iter: 200_000, print: Show);

	[Fact]
	public void Inline_never_yields_raw_html_or_swallows_what_follows() =>
		ModelOutput.Sample(
			text => AssertDocument("- **" + ModelText.Inline(text) + "**\n\n# After", text),
			iter: 100_000, print: Show);

	private static void AssertContained(string text)
	{
		var body = ModelText.Block(text);

		// On its own, and re-indented under a bullet the way the renderers place it.
		AssertDocument(body + "\n\n# After", text);
		AssertDocument("- **t**  \n  " + body.Replace("\n", "\n  ") + "\n\n# After", text);
		AssertDocument("- a\n  - **t**  \n    " + body.Replace("\n", "\n    ") + "\n\n# After", text);
	}

	private static void AssertDocument(string markdown, string input)
	{
		var document = Markdown.Parse(markdown, Pipeline);

		Assert.False(
			document.Descendants().Any(n => n is HtmlBlock or HtmlInline),
			$"raw HTML from {Show(input)} in {Show(markdown)}");
		Assert.True(
			document.LastOrDefault() is HeadingBlock { Inline.FirstChild: LiteralInline literal }
				&& literal.Content.ToString() == "After",
			$"following heading lost after {Show(input)} in {Show(markdown)}");
	}

	private static string Show(string s) => System.Text.Json.JsonSerializer.Serialize(s);
}
