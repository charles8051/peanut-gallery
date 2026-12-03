using System.Collections.Generic;
using System.Linq;
using CsCheck;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

// A persona's comment marker is CommentRenderer.Marker(id). An id whose marker another comment
// already uses would make that persona's comment look like the panel comment, the metrics ledger or
// the diff-too-large notice.
public class ReservedPersonaIdTests
{
	[Fact]
	public void Each_reserved_id_is_the_marker_of_another_comment()
	{
		Assert.Equal(CommentRenderer.Marker(PanelCommentRenderer.PanelId), CommentRenderer.Marker("panel"));
		Assert.True(MetricsLedger.IsLedger(CommentRenderer.Marker("metrics")));
		Assert.Equal(DiffLimit.Marker, CommentRenderer.Marker("diff-too-large"));
		Assert.Equal(3, PersonaIdentity.Reserved.Count);
	}

	[Fact]
	public void The_reserved_set_cannot_be_cast_back_and_changed()
	{
		Assert.ThrowsAny<System.NotSupportedException>(
			() => ((ICollection<string>)PersonaIdentity.Reserved).Remove(PanelCommentRenderer.PanelId));
		Assert.Contains(PanelCommentRenderer.PanelId, PersonaIdentity.Reserved);
	}

	[Theory]
	[InlineData("Panel", "panel-2")]
	[InlineData("metrics", "metrics-2")]
	[InlineData("Diff too large", "diff-too-large-2")]
	public void A_convened_lens_that_slugs_to_a_reserved_id_gets_a_suffix(string lens, string expected)
	{
		Assert.Equal(expected, PersonaIdentity.MakeUnique([], PersonaIdentity.FromLens(lens)));
	}

	[Theory]
	[InlineData("panel")]
	[InlineData("Metrics")]
	[InlineData("diff-too-large")]
	public void A_configured_persona_with_a_reserved_id_is_a_validation_error(string id)
	{
		var config = TestData.FullConfig with
		{
			Personas = [TestData.Architect with { Id = id }],
			Assignments = [],
		};

		Assert.Contains(ConfigValidation.Validate(config), p => p.Scope == $"persona:{id}" && p.Message.Contains("reserved"));
	}

	[Fact]
	public void MakeUnique_never_returns_a_reserved_or_taken_id() =>
		Gen.Select(
				Gen.OneOfConst("panel", "metrics", "diff-too-large", "panel-2", "a", "PANEL").Array[0, 5],
				Gen.OneOfConst("panel", "Metrics", "diff-too-large", "a", "reviewer"))
			.Sample((taken, candidate) =>
			{
				var id = PersonaIdentity.MakeUnique(taken, candidate);
				return !PersonaIdentity.Reserved.Contains(id)
					&& !taken.Contains(id, System.StringComparer.OrdinalIgnoreCase);
			});
}
