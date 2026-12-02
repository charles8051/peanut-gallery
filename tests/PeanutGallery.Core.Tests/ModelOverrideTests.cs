using System.Linq;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

public class ModelOverrideTests
{
	private static readonly ModelRef Override = new("fireworks", "accounts/fireworks/models/kimi");

	private static PeanutConfig AutoConfig => TestData.FullConfig with
	{
		Panel = PanelMode.SeedAndAuto,
		Comment = CommentMode.Panel,
		Orchestrator = new ModelRef("openrouter", "orch"),
		PersonaModel = new ModelRef("openrouter", "gen"),
		Conversation = new ConversationPolicy(ConversationMode.Reconcile, ["@pg"], new ModelRef("openrouter", "rec")),
	};

	[Theory]
	[InlineData("openrouter:openai/gpt-5.6-luna", "openrouter", "openai/gpt-5.6-luna")]
	[InlineData("openrouter:~openai/gpt-luna-latest", "openrouter", "~openai/gpt-luna-latest")]
	[InlineData("openrouter:meta/llama:free", "openrouter", "meta/llama:free")]
	public void Parses_provider_colon_model_id_splitting_on_the_first_colon(string text, string provider, string modelId)
	{
		Assert.Equal(new ModelRef(provider, modelId), ModelOverride.Parse(text));
	}

	[Theory]
	[InlineData("")]
	[InlineData("openai/gpt-5.6-luna")]
	[InlineData(":openai/gpt-5.6-luna")]
	[InlineData("openrouter:")]
	[InlineData("open router:m")]
	[InlineData("openrouter: m")]
	public void Rejects_anything_that_is_not_provider_colon_model_id(string text)
	{
		Assert.Null(ModelOverride.Parse(text));
	}

	[Fact]
	public void Round_trips_what_a_rendered_comment_shows()
	{
		Assert.Equal(Override, ModelOverride.Parse(Override.ToString()));
	}

	[Fact]
	public void Replaces_every_model_the_config_names()
	{
		var result = ModelOverride.Apply(AutoConfig, Override);

		Assert.All(result.Personas, p => Assert.Equal(Override, p.Model));
		Assert.Equal(Override, result.Orchestrator);
		Assert.Equal(Override, result.PersonaModel);
		Assert.Equal(Override, result.Conversation!.Model);
	}

	[Fact]
	public void Leaves_everything_else_alone()
	{
		var before = AutoConfig;
		var result = ModelOverride.Apply(before, Override);

		Assert.Equal(before.Personas.Select(p => p with { Model = Override }), result.Personas);
		Assert.Equal(before.Conversation!.Mode, result.Conversation!.Mode);
		Assert.Equal(before.Conversation.MentionTokens, result.Conversation.MentionTokens);
		Assert.Equal(before.Panel, result.Panel);
		Assert.Equal(before.Providers, result.Providers);
		Assert.Equal(before.Assignments, result.Assignments);
	}

	[Fact]
	public void An_unset_slot_stays_unset()
	{
		var config = TestData.FullConfig with { Conversation = new ConversationPolicy(ConversationMode.Reconcile) };

		var result = ModelOverride.Apply(config, Override);

		Assert.Null(result.Orchestrator);
		Assert.Null(result.PersonaModel);
		Assert.Null(result.Conversation!.Model);
		Assert.Null(ModelOverride.Apply(TestData.FullConfig, Override).Conversation);
	}

	[Fact]
	public void An_override_through_an_unknown_provider_is_reported_by_validation()
	{
		var result = ModelOverride.Apply(AutoConfig, new ModelRef("ghost", "m"));

		var scopes = ConfigValidation.Validate(result)
			.Where(p => p.Message.Contains("unknown provider 'ghost'"))
			.Select(p => p.Scope)
			.ToList();

		Assert.Contains("orchestrator", scopes);
		Assert.Contains("personaModel", scopes);
		Assert.Contains("conversation.model", scopes);
		Assert.All(AutoConfig.Personas, p => Assert.Contains($"persona:{p.Id}", scopes));
	}

	[Fact]
	public void An_override_through_a_declared_provider_stays_valid()
	{
		Assert.Empty(ConfigValidation.Validate(ModelOverride.Apply(AutoConfig, Override)));
	}
}
