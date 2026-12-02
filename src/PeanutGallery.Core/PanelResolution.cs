using System;
using System.Collections.Generic;

namespace PeanutGallery.Core;

/// <summary>Where the panel for this turn came from.</summary>
public enum PanelSource
{
	/// <summary>The committed config, re-read this turn (fixed mode).</summary>
	Configured,

	/// <summary>The panel frozen at PR-open, reused unchanged.</summary>
	Pinned,

	/// <summary>Nothing pinned yet in a dynamic mode: the caller must orchestrate, then pin.</summary>
	NeedsGeneration,
}

/// <summary>The panel to review with, and whether the caller still owes a pin.</summary>
/// <param name="Panel">Empty when <see cref="Source"/> is <see cref="PanelSource.NeedsGeneration"/>.</param>
public sealed record PanelDecision(PanelSource Source, IReadOnlyList<Persona> Panel);

/// <summary>The panel a planning turn reviews with, and whether it is worth freezing.</summary>
/// <param name="Pin">False when nothing generated made it onto the panel: the caller reviews with
/// <paramref name="Panel"/> this turn and leaves the PR unpinned, so the next run plans again.</param>
public sealed record PlannedPanel(IReadOnlyList<Persona> Panel, bool Pin);

/// <summary>
/// Decides which panel reviews this turn. The whole of auto mode's correctness lives here: a
/// dynamic panel must be generated at most ONCE per PR, and every later turn must get exactly the
/// personas that already own comments (auto-panel ADR, Decision 2).
///
/// <para>Fixed mode deliberately ignores pinning. There the committed config is the source of
/// truth and an operator editing it mid-PR should see the change take effect - pinning would turn
/// a config edit into a silent no-op, which is the opposite of what a fixed panel is for.</para>
///
/// <para>Pure: values in, a decision out. Orchestrating and writing the pin are shell work.</para>
/// </summary>
public static class PanelResolution
{
	public static PanelDecision Resolve(
		PanelMode mode, PinnedPanel? pinned, IReadOnlyList<Persona> configured)
	{
		if (mode == PanelMode.Fixed)
		{
			return new PanelDecision(PanelSource.Configured, configured);
		}

		// A pin with no personas is not a pin; Extract already refuses those, and this is the
		// belt to that braces - reviewing with nobody would look like a clean review.
		if (pinned is { Personas.Count: > 0 })
		{
			return new PanelDecision(PanelSource.Pinned, pinned.Personas);
		}

		return new PanelDecision(PanelSource.NeedsGeneration, []);
	}

	/// <summary>
	/// Settle a <see cref="PanelSource.NeedsGeneration"/> turn once the orchestrator has answered
	/// (or failed, which arrives here as an empty <paramref name="generated"/>).
	///
	/// <para>Only a panel the orchestrator actually added to is pinned. A pin is what stops the
	/// orchestrator ever running again on this PR, and the seed alone is not a plan: it is the
	/// configured panel, which a fallback reviews with anyway. Pinning it would freeze seedAndAuto
	/// as fixed-for-life on exactly the PRs that open small and grow (#19), where auto mode in the
	/// same position retries. Asking "did generation contribute?" rather than "is the merged panel
	/// non-empty?" is what makes the two modes agree - in auto the seed is empty, so the two
	/// questions coincide.</para>
	///
	/// <para>The retry this leaves open is unbounded on purpose. It costs one orchestrator call per
	/// run - the call auto mode has always retried - and the planner already skips it when there
	/// is no diff to plan from or the seed fills the cap. The PR it is for may only grow code many
	/// pushes in, so a small attempt count would cut off the case it exists for, and any bound
	/// needs retry state persisted in the PR comment: machinery out of proportion to one call.</para>
	/// </summary>
	public static PlannedPanel Settle(
		IReadOnlyList<Persona> configured, IReadOnlyList<Persona> seed, IReadOnlyList<Persona> generated,
		int cap = PanelFence.MaxPersonas)
	{
		var merged = Merge(seed, generated, cap);
		var seedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var p in seed)
		{
			seedIds.Add(p.Id);
		}

		// Merge keeps every distinct seed id, so anything beyond them is a generated persona that
		// survived the cap. A seed that already fills the cap therefore never pins either. The
		// fallback still goes through Merge: a persona assigned twice must not reach the runner
		// twice, which keys its sessions by id.
		return merged.Count > seedIds.Count
			? new PlannedPanel(merged, Pin: true)
			: new PlannedPanel(Merge(configured, [], cap), Pin: false);
	}

	/// <summary>
	/// The panel a dynamic mode should pin: the seed (empty in <see cref="PanelMode.Auto"/>) plus
	/// the generated personas, de-duplicated by id with the SEED winning. A curated persona is
	/// hand-tuned house knowledge; an orchestrator that proposes the same id should not be able to
	/// quietly replace it. Ids are made unique rather than dropped, so a generated persona with a
	/// colliding lens still gets to review under its own marker.
	///
	/// <para>Generated personas are bounded by <see cref="PanelFence.AdditionalSlots"/> here as
	/// well as at the fence. Belt and braces on purpose: this is the value that gets PINNED, and
	/// <see cref="PanelCodec.Extract"/> clamps on read - so a merged panel over the cap would
	/// review at full size on the turn that planned it and silently shrink on every turn after,
	/// orphaning the comments its dropped members already own.</para>
	///
	/// <para>The seed is never truncated. A cap is a bound on what an orchestrator may INVENT; an
	/// operator who configures more personas than the cap has said what they want, and dropping
	/// one of those on their behalf would be a config edit nobody asked for.</para>
	/// </summary>
	public static IReadOnlyList<Persona> Merge(
		IReadOnlyList<Persona> seed, IReadOnlyList<Persona> generated, int cap = PanelFence.MaxPersonas)
	{
		var merged = new List<Persona>(seed.Count + generated.Count);
		var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var p in seed)
		{
			if (taken.Add(p.Id))
			{
				merged.Add(p);
			}
		}

		var slots = PanelFence.AdditionalSlots(cap, merged.Count);
		foreach (var p in generated)
		{
			if (slots == 0)
			{
				break;
			}

			slots--;

			var id = PersonaIdentity.MakeUnique(taken, string.IsNullOrWhiteSpace(p.Id)
				? PersonaIdentity.FromLens(p.Lens)
				: p.Id);
			taken.Add(id);
			merged.Add(p.Id == id ? p : p with { Id = id });
		}

		return merged;
	}
}
