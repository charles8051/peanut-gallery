using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

public class SkipPolicyTests
{
	private static PullRequestMeta Pr(string[]? labels = null, string title = "", string body = "", bool draft = false)
		=> new(labels ?? [], title, body, draft);

	[Fact]
	public void Default_skips_on_the_skip_label_case_insensitively()
	{
		var (skip, reason) = SkipPolicy.Default.Evaluate(Pr(labels: ["Peanut-Gallery: Skip"]));
		Assert.True(skip);
		Assert.Contains("label", reason!);
	}

	[Fact]
	public void Default_skips_on_a_title_or_body_marker()
	{
		Assert.True(SkipPolicy.Default.Evaluate(Pr(title: "WIP [skip-review] do not review")).Skip);
		Assert.True(SkipPolicy.Default.Evaluate(Pr(body: "please skip this one\n[no-peanut-gallery]")).Skip);
	}

	[Fact]
	public void Default_does_not_skip_drafts()
	{
		Assert.False(SkipPolicy.Default.Evaluate(Pr(draft: true)).Skip);
	}

	[Fact]
	public void Drafts_true_skips_a_draft()
	{
		var (skip, reason) = (SkipPolicy.Default with { Drafts = true }).Evaluate(Pr(draft: true));
		Assert.True(skip);
		Assert.Equal("draft PR", reason);
	}

	[Fact]
	public void No_signals_means_no_skip()
	{
		Assert.False(SkipPolicy.Default.Evaluate(Pr(labels: ["bug"], title: "fix the thing")).Skip);
	}

	[Fact]
	public void Custom_labels_and_markers_are_honored()
	{
		var policy = new SkipPolicy(["wip"], ["@@noreview@@"], false);
		Assert.True(policy.Evaluate(Pr(labels: ["WIP"])).Skip);
		Assert.True(policy.Evaluate(Pr(body: "x\n@@noreview@@\ny")).Skip);
		Assert.False(policy.Evaluate(Pr(labels: ["no-review"])).Skip); // not in the custom set
	}

	// #20: describing the opt-out must not perform it. Each body below is how a PR that documents
	// or changes the skip feature naturally mentions the marker.
	[Theory]
	[InlineData("Opt a PR out with the label, or [skip-review] in the title/body.")]
	[InlineData("Opt a PR out with the label, or `[skip-review]` in the title/body.")]
	[InlineData("Example:\n\n```\n[skip-review]\n```\n")]
	[InlineData("Example:\n\n~~~text\n  [skip-review]\n~~~\n")]
	[InlineData("Example:\n````md\n```\n[skip-review]\n```\n````\n")]
	[InlineData("> [skip-review]")]
	[InlineData("- [skip-review]")]
	public void A_body_that_documents_the_marker_is_still_reviewed(string body)
	{
		var (skip, reason) = SkipPolicy.Default.Evaluate(Pr(title: "docs: explain the opt-out", body: body));
		Assert.False(skip, reason);
	}

	[Theory]
	[InlineData("[skip-review]")]
	[InlineData("Generated change, nothing to review.\n\n[skip-review]\n")]
	[InlineData("Generated change.\r\n  [SKIP-REVIEW]  \r\n")]
	[InlineData("```\nexample\n```\n[skip-review]")]
	public void A_marker_alone_on_a_body_line_skips(string body)
	{
		var (skip, reason) = SkipPolicy.Default.Evaluate(Pr(body: body));
		Assert.True(skip);
		Assert.Contains("[skip-review]", reason!);
	}

	[Theory]
	[InlineData("docs: document the `[skip-review]` marker")]
	[InlineData("docs: document the ``[skip-review]`` marker")]
	public void A_marker_in_a_title_code_span_is_still_reviewed(string title)
	{
		Assert.False(SkipPolicy.Default.Evaluate(Pr(title: title)).Skip);
	}

	[Theory]
	[InlineData("[skip-review] bump lockfile")]
	[InlineData("bump lockfile [Skip-Review]")]
	[InlineData("bump `lockfile` [skip-review]")]
	[InlineData("bump ` stray backtick [skip-review]")]
	public void A_marker_in_a_title_outside_a_code_span_skips(string title)
	{
		Assert.True(SkipPolicy.Default.Evaluate(Pr(title: title)).Skip);
	}
}
