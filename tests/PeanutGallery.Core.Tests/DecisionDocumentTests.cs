using System.Linq;
using CsCheck;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

public class DecisionDocumentTests
{
	private static DecisionDocument Parse(string body, string front = "id: pay-adr\ntype: feature-adr\n") =>
		DecisionDocument.Parse("docs/pay/adr.md", $"---\n{front}---\n\n{body}");

	[Theory]
	[InlineData("id: pay-adr\n", "pay-adr")]
	[InlineData("type: adr\nid: pay-adr   # never changes\n", "pay-adr")]
	[InlineData("id: \"pay-adr\"\n", "pay-adr")]
	[InlineData("id: 'pay-adr'\n", "pay-adr")]
	[InlineData("type: adr\n", null)]
	[InlineData("id: Pay_ADR\n", null)]
	[InlineData("relations:\n  id: nested\n", null)] // only a top-level id
	public void The_id_is_the_frontmatter_scalar_and_nothing_else(string front, string? expected) =>
		Assert.Equal(expected, Parse("## Decision 1\n", front).Id);

	[Fact]
	public void A_byte_order_mark_does_not_hide_the_frontmatter()
	{
		var utf8 = System.Text.Encoding.UTF8;
		// Decoded the way the contents API path decodes it, which keeps the mark.
		var text = utf8.GetString([.. utf8.GetPreamble(), .. utf8.GetBytes("---\nid: pay-adr\n---\n\n## Decision 1\n\nText.\n")]);
		Assert.Equal('\uFEFF', text[0]);

		var doc = DecisionDocument.Parse("docs/pay/adr.md", text);

		Assert.Equal("pay-adr", doc.Id);
		Assert.Single(doc.Decisions);
	}

	[Fact]
	public void A_doc_without_frontmatter_has_no_id_and_no_decisions()
	{
		var doc = DecisionDocument.Parse("docs/pay/adr.md", "# Pay\n\n## Decision 1\n\nText.\n");

		Assert.Null(doc.Id);
		Assert.Empty(doc.Decisions);
	}

	[Fact]
	public void Frontmatter_that_never_closes_is_not_frontmatter() =>
		Assert.Null(DecisionDocument.Parse("a.md", "---\nid: pay-adr\n## Decision 1\n").Id);

	[Theory]
	[InlineData("## Decision 3", 3)]
	[InlineData("### Decision 3 — Retry", 3)]
	[InlineData("#### Decision 3: Retry", 3)]
	[InlineData("## Decision 3 - Retry", 3)]
	[InlineData("## Decision 3. Retry", 3)]
	[InlineData("## Decision 3 (amended)", 3)]
	[InlineData("## Decision 0", 0)]
	[InlineData("## **Decision 3**: Retry", 3)]
	[InlineData("## **Decision 3** — Retry", 3)]
	[InlineData("## __Decision 3__ (amended)", 3)]
	[InlineData("## Decision 3 ##", 3)]
	[InlineData("# Decision 3", null)] // level 1
	[InlineData("##### Decision 3", null)] // level 5
	[InlineData("## Decision 3 is a layering inversion", null)]
	[InlineData("## **Decision 3** is a layering inversion", null)]
	[InlineData("## Decision 03", null)]
	[InlineData("## Decision 1234567", null)]
	[InlineData("## Decisions", null)]
	[InlineData("##Decision 3", null)] // not an ATX heading
	[InlineData("    ## Decision 3", null)] // indented code
	public void A_decision_is_a_level_2_to_4_heading_that_starts_Decision_N(string heading, int? number)
	{
		var doc = Parse(heading + "\n\nText.\n");

		Assert.Equal(number is { } n ? [n] : [], doc.Decisions.Select(d => d.Id.Number));
	}

	[Fact]
	public void A_section_runs_to_the_next_heading_at_the_same_or_a_higher_level()
	{
		var doc = Parse(
			"## Decision 1 — One\n\nBody one.\n\n### Detail\n\nStill one.\n\n## Other\n\nNot one.\n");

		var one = Assert.Single(doc.Decisions);
		Assert.Equal(new DecisionId("pay-adr", 1), one.Id);
		Assert.Equal("## Decision 1 — One\n\nBody one.\n\n### Detail\n\nStill one.", one.Text);
		Assert.Equal("docs/pay/adr.md", one.Path);
	}

	[Fact]
	public void A_nested_decision_heading_ends_the_section_above_it()
	{
		var doc = Parse("## Decisions\n\n## Decision 1\n\nOne.\n\n### Decision 2\n\nTwo.\n");

		Assert.Equal(["## Decision 1\n\nOne.", "### Decision 2\n\nTwo."], doc.Decisions.Select(d => d.Text));
	}

	[Fact]
	public void Fenced_code_is_neither_a_heading_nor_a_supersession()
	{
		var doc = Parse(
			"## Decision 1\n\n```md\n## Decision 2\nSuperseded-by: [[pay-adr/D9]]\n```\n\n~~~~\n# not a heading\n~~~~\n\nAfter.\n");

		var one = Assert.Single(doc.Decisions);
		Assert.False(one.IsSuperseded);
		Assert.EndsWith("After.", one.Text);
	}

	[Theory]
	[InlineData("Superseded-by: [[pay-adr/D4]]", "pay-adr/D4")]
	[InlineData("Superseded-by: [[other-adr/D2]] (moved)", "other-adr/D2")]
	[InlineData("**Superseded-by:** [[pay-adr/D4]]", "pay-adr/D4")]
	[InlineData("Superseded-by: pay-adr/D4", "pay-adr/D4")]
	public void A_superseded_by_line_names_the_decision_that_replaced_this_one(string line, string target)
	{
		var one = Assert.Single(Parse($"## Decision 1\n\n{line}\n").Decisions);

		Assert.True(one.IsSuperseded);
		Assert.Equal(target, one.SupersededBy?.ToString());
	}

	[Fact]
	public void A_superseded_by_line_naming_no_decision_still_supersedes()
	{
		var one = Assert.Single(Parse("## Decision 1\n\nSuperseded-by: [[pay-adr]]\n").Decisions);

		Assert.True(one.IsSuperseded);
		Assert.Null(one.SupersededBy);
	}

	[Fact]
	public void A_superseded_by_line_in_the_next_section_belongs_to_that_section()
	{
		var doc = Parse("## Decision 1\n\nOne.\n\n## Decision 2\n\nSuperseded-by: [[pay-adr/D3]]\n");

		Assert.Equal([false, true], doc.Decisions.Select(d => d.IsSuperseded));
	}

	[Fact]
	public void A_repeated_number_keeps_the_first_heading()
	{
		var doc = Parse("## Decision 1\n\nFirst.\n\n## Decision 1\n\nSecond.\n");

		Assert.Equal("## Decision 1\n\nFirst.", Assert.Single(doc.Decisions).Text);
	}

	[Fact]
	public void Crlf_text_parses_like_lf_text() =>
		Assert.Equal(
			Parse("## Decision 1\n\nOne.\n").Decisions,
			DecisionDocument.Parse("docs/pay/adr.md", "---\r\nid: pay-adr\r\n---\r\n\r\n## Decision 1\r\n\r\nOne.\r\n").Decisions);

	// ---- properties ----

	private static readonly Gen<string> Line = Gen.OneOfConst(
		"## Decision 1", "### Decision 2: x", "#### Decision 3", "## Decision 1", "# Top", "## Other",
		"### Sub", "```", "~~~", "Superseded-by: [[pay-adr/D2]]", "text", "", "    ## Decision 4", "---");

	private static readonly Gen<string> Body = Line.Array[0, 25].Select(l => string.Join('\n', l));

	[Fact]
	public void Parsing_is_total_and_sections_are_distinct_and_headed_in_the_text()
	{
		Body.Sample(body =>
		{
			var text = "---\nid: pay-adr\n---\n" + body;
			var doc = DecisionDocument.Parse("a.md", text);
			var numbers = doc.Decisions.Select(d => d.Id.Number).ToList();
			var positions = doc.Decisions.Select(d => text.IndexOf(d.Text, System.StringComparison.Ordinal)).ToList();
			return numbers.Distinct().Count() == numbers.Count
				&& doc.Decisions.All(d => d.Text.StartsWith('#') && d.Id.DocId == "pay-adr")
				&& positions.All(p => p >= 0);
		});
	}

	[Fact]
	public void Any_text_parses_without_throwing() =>
		Gen.String.Sample(s => DecisionDocument.Parse("a.md", s) is not null);
}
