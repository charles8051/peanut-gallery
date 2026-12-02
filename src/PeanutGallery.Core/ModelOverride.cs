using System.Linq;

namespace PeanutGallery.Core;

/// <summary>
/// One model for the whole panel, chosen at run time (the <c>model</c> action input /
/// <c>--model</c> flag) rather than in a committed config. Without it, changing the model of the
/// bundled default panel meant forking the whole config into the repo (#34).
/// </summary>
public static class ModelOverride
{
	/// <summary>
	/// Reads <c>provider:modelId</c>, the same form <see cref="ModelRef.ToString"/> writes, so a
	/// value copied from a rendered comment round-trips. Split on the FIRST colon only: model ids
	/// may carry their own (<c>openrouter:meta/llama:free</c>). Null when the text is not that shape.
	/// </summary>
	public static ModelRef? Parse(string text)
	{
		var colon = text.IndexOf(':');
		if (colon < 0)
		{
			return null;
		}

		var provider = text[..colon];
		var modelId = text[(colon + 1)..];
		return IsToken(provider) && IsToken(modelId) ? new ModelRef(provider, modelId) : null;
	}

	/// <summary>
	/// Every model the config names, replaced by <paramref name="model"/>: each persona's, the
	/// orchestrator, the persona model, and the conversation model. A slot the config left unset
	/// stays unset — its fallback already resolves to one of the replaced models, and filling it
	/// would switch on behaviour (an orchestrator under a fixed panel) the config did not ask for.
	/// </summary>
	public static PeanutConfig Apply(PeanutConfig config, ModelRef model) => config with
	{
		Personas = config.Personas.Select(p => p with { Model = model }).ToList(),
		Orchestrator = config.Orchestrator is null ? null : model,
		PersonaModel = config.PersonaModel is null ? null : model,
		Conversation = config.Conversation is { Model: not null } c ? c with { Model = model } : config.Conversation,
	};

	private static bool IsToken(string s) => s.Length > 0 && !s.Any(char.IsWhiteSpace);
}
