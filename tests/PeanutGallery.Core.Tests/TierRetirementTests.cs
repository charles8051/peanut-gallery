using System.Collections.Generic;
using System.Linq;
using System.Text;
using CsCheck;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

// The first release of retiring the agent tier: the raw config is scanned for personas that still
// ask for it, and validation warns once per such persona without failing.
public class TierRetirementTests
{
	private static readonly ModelRef Model = new("openrouter", "m");

	// A tier as config might spell it: the retired name in several casings, the live name, a number,
	// or nothing at all. Null means the key is omitted.
	private static readonly Gen<(string? Json, bool Agent)> Tier = Gen.OneOfConst<(string?, bool)>(
		("\"agent\"", true), ("\"AGENT\"", true), ("\" Agent \"", true), ("1", true), ("\"1\"", true), ("\" 1 \"", true),
		("\"diff\"", false), ("\"0\"", false), ("\"Diff\"", false), ("0", false), ("null", false), ("\"\"", false), (null, false));

	private static readonly Gen<(string Id, string? Tier, bool Agent)> PersonaGen =
		Gen.Select(Gen.Int[0, 5], Tier, (n, t) => ($"p{n}", t.Json, t.Agent));

	private static string ConfigJson(IEnumerable<(string Id, string? Tier, bool Agent)> personas, bool upperKeys = false)
	{
		var sb = new StringBuilder("{\"providers\":[],\"").Append(upperKeys ? "Personas" : "personas").Append("\":[");
		sb.Append(string.Join(",", personas.Select(p => PersonaJson(p, upperKeys))));
		return sb.Append("]}").ToString();
	}

	private static string PersonaJson((string Id, string? Tier, bool Agent) p, bool upperKeys) =>
		"{\"id\":\"" + p.Id + "\"" + (p.Tier is null ? "" : ",\"" + (upperKeys ? "Tier" : "tier") + "\":" + p.Tier) + "}";

	private static PeanutConfig Config(params string[] ids) => new(
		Providers: [new ProviderConfig("openrouter", "https://x", "K")],
		Personas: ids.Select(id => new Persona(id, id, "lens", ReviewTier.Diff, Model, 0.5, "p")).ToList(),
		Repos: [],
		Assignments: []);

	[Fact]
	public void The_scan_names_exactly_the_agent_tier_personas_in_document_order_once_each()
	{
		Gen.Select(PersonaGen.List[0, 8], Gen.Bool).Sample(t =>
		{
			var (personas, upperKeys) = t;
			var expected = personas.Where(p => p.Agent).Select(p => p.Id).Distinct().ToList();

			Assert.Equal(expected, TierRetirement.AgentTierPersonaIds(ConfigJson(personas, upperKeys)));
		});
	}

	[Fact]
	public void The_single_persona_scan_agrees_with_the_config_scan()
	{
		// A persona-library file is one persona object: it names its id exactly when the same
		// persona inside a config's persona list would be named.
		Gen.Select(PersonaGen, Gen.Bool).Sample(t =>
		{
			var (persona, upperKeys) = t;
			var config = ConfigJson([persona], upperKeys);
			var single = PersonaJson(persona, upperKeys);

			Assert.Equal(persona.Agent ? persona.Id : null, TierRetirement.AgentTierPersonaId(single));
			Assert.Equal(TierRetirement.AgentTierPersonaIds(config).SingleOrDefault(), TierRetirement.AgentTierPersonaId(single));
		});
	}

	[Theory]
	[InlineData("{ not json")]
	[InlineData("[]")]
	[InlineData("{\"tier\": \"agent\"}")]
	[InlineData("{\"id\": 4, \"tier\": \"agent\"}")]
	[InlineData("{\"personas\": [{\"id\": \"x\", \"tier\": \"agent\"}]}")]
	public void The_single_persona_scan_is_total(string json) =>
		Assert.Null(TierRetirement.AgentTierPersonaId(json));

	[Fact]
	public void Validation_warns_once_per_configured_agent_persona_and_never_errors_for_it()
	{
		Gen.Select(Gen.Int[0, 5].List[0, 6], Gen.Int[0, 7].List[0, 8], (configured, flagged) => (configured, flagged))
			.Sample(t =>
			{
				var ids = t.configured.Distinct().Select(n => $"p{n}").ToArray();
				var flagged = t.flagged.Select(n => $"p{n}").ToList();

				var problems = ConfigValidation.Validate(Config(ids), flagged);

				var warned = problems.Where(p => p.Severity == ConfigSeverity.Warning).Select(p => p.Scope).ToList();
				var expected = flagged.Where(ids.Contains).Distinct().Select(id => $"persona:{id}").ToList();
				Assert.Equal(expected, warned);
				Assert.False(ConfigValidation.HasErrors(problems));
			});
	}

	[Fact]
	public void An_agent_persona_is_warned_about_and_a_diff_persona_is_not()
	{
		const string json = """
			{ "personas": [
			  { "id": "contrarian", "tier": "agent" },
			  { "id": "architect", "tier": "diff" },
			  { "id": "bug-hunter" }
			] }
			""";

		var problems = ConfigValidation.Validate(
			Config("contrarian", "architect", "bug-hunter"), TierRetirement.AgentTierPersonaIds(json));

		var warning = Assert.Single(problems);
		Assert.Equal("persona:contrarian", warning.Scope);
		Assert.Equal(ConfigSeverity.Warning, warning.Severity);
		Assert.Contains("\"tier\": \"agent\" is retired", warning.Message);
		Assert.False(ConfigValidation.HasErrors(problems));
	}

	[Fact]
	public void A_warning_does_not_hide_a_real_error()
	{
		var config = Config("contrarian") with
		{
			Personas = [new Persona("contrarian", "c", "l", ReviewTier.Diff, new ModelRef("nowhere", "m"), 0.5, "p")],
		};

		var problems = ConfigValidation.Validate(config, ["contrarian"]);

		Assert.True(ConfigValidation.HasErrors(problems));
		Assert.Single(problems, p => p.Severity == ConfigSeverity.Warning);
	}

	[Fact]
	public void Without_scan_results_validation_is_unchanged() =>
		Assert.Empty(ConfigValidation.Validate(Config("contrarian")));

	[Theory]
	[InlineData("{ not json")]
	[InlineData("[]")]
	[InlineData("{}")]
	[InlineData("{\"personas\": 3}")]
	[InlineData("{\"personas\": [3, {\"tier\": \"agent\"}, {\"id\": 4, \"tier\": \"agent\"}]}")]
	public void The_scan_is_total(string json) =>
		Assert.Empty(TierRetirement.AgentTierPersonaIds(json));

	[Fact]
	public void The_notice_names_each_persona_and_is_null_when_there_are_none()
	{
		Assert.Null(TierRetirement.Notice([]));
		var notice = TierRetirement.Notice(["contrarian", "deep"]);
		Assert.Contains("contrarian, deep", notice);
		Assert.Contains("diff tier", notice);
	}
}
