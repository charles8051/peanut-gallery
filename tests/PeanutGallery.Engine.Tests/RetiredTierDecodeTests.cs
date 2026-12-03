using System.Linq;
using PeanutGallery.Core;
using PeanutGallery.Engine;
using Xunit;

namespace PeanutGallery.Engine.Tests;

// The config codec's half of retiring the agent tier: every spelling the old enum converter
// accepted still decodes, all of them to diff, and the decode reports which personas asked for agent.
public class RetiredTierDecodeTests
{
    private static string Config(string tier) => $$"""
        {
          "providers": [ { "name": "openrouter", "baseUrl": "https://x", "apiKeyEnv": "K" } ],
          "personas": [
            { "id": "contrarian", "name": "c", "lens": "c", "tier": {{tier}},
              "model": { "provider": "openrouter", "modelId": "m" }, "systemPrompt": "p" },
            { "id": "architect", "name": "a", "lens": "a", "tier": "diff",
              "model": { "provider": "openrouter", "modelId": "m" }, "systemPrompt": "p" }
          ],
          "repos": [], "assignments": []
        }
        """;

    [Theory]
    [InlineData("\"agent\"")]
    [InlineData("\"Agent\"")]
    [InlineData("\"AGENT\"")]
    [InlineData("1")]
    [InlineData("\"1\"")]
    [InlineData("\" 1 \"")]
    [InlineData("\"diff\"")]
    [InlineData("\"DIFF\"")]
    [InlineData("0")]
    [InlineData("\"0\"")]
    [InlineData("\" 0 \"")]
    [InlineData("\"01\"")]
    [InlineData("\"+1\"")]
    [InlineData("\"00\"")]
    [InlineData("\"-0\"")]
    public void Every_accepted_tier_decodes_to_diff_in_a_config(string tier) =>
        Assert.All(ConfigCodec.Parse(Config(tier)).Personas, p => Assert.Equal(ReviewTier.Diff, p.Tier));

    [Theory]
    [InlineData("\"agent\"")]
    [InlineData("\"diff\"")]
    [InlineData("\"1\"")]
    [InlineData("\"0\"")]
    public void A_persona_library_file_decodes_agent_to_diff(string tier)
    {
        // The desktop's persona library reads one persona per file through the same codec.
        var persona = ConfigCodec.Parse<Persona>($$"""
            { "id": "x", "name": "x", "lens": "x", "tier": {{tier}},
              "model": { "provider": "p", "modelId": "m" }, "systemPrompt": "s" }
            """);

        Assert.Equal(ReviewTier.Diff, persona!.Tier);
    }

    [Theory]
    [InlineData("\"tools\"")]
    [InlineData("7")]
    [InlineData("\"7\"")]
    [InlineData("\"-1\"")]
    [InlineData("\"\"")]
    [InlineData("true")]
    public void An_unknown_tier_is_still_malformed(string tier) =>
        Assert.Throws<ConfigFormatException>(() => ConfigCodec.Parse(Config(tier)));

    [Theory]
    [InlineData("\"agent\"")]
    [InlineData("1")]
    [InlineData("\"1\"")]
    [InlineData("\"01\"")]
    [InlineData("\"+1\"")]
    public void Decode_names_the_personas_that_set_agent(string tier)
    {
        var (config, agentTier) = ConfigCodec.Decode(Config(tier));

        Assert.Equal(["contrarian"], agentTier);
        Assert.Equal(ReviewTier.Diff, config.Personas.Single(p => p.Id == "contrarian").Tier);
        Assert.Empty(ConfigCodec.Decode(Config("\"diff\"")).AgentTierPersonaIds);
        Assert.Empty(ConfigCodec.Decode(Config("\"0\"")).AgentTierPersonaIds);
    }

    [Fact]
    public void A_diff_tier_writes_back_as_diff()
    {
        var once = ConfigCodec.Serialize(ConfigCodec.Parse(Config("\"agent\"")));

        Assert.DoesNotContain("\"agent\"", once);
        Assert.Contains("\"tier\": \"diff\"", once);
    }

    [Fact]
    public void Serializing_an_agent_persona_writes_diff()
    {
        var persona = new Persona("c", "c", "c", ReviewTier.Agent, new ModelRef("openrouter", "m"), null, "p");
        var json = ConfigCodec.Serialize(persona);
        Assert.Contains("\"tier\": \"diff\"", json);
        Assert.DoesNotContain("agent", json, System.StringComparison.OrdinalIgnoreCase);
    }
}
