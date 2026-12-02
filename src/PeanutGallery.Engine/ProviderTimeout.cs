using System;

namespace PeanutGallery.Engine;

/// <summary>
/// Pure: recognises the provider SDK abandoning a call on its own network timeout, and words the
/// failure a reader sees. The SDK reports that timeout as a <see cref="TaskCanceledException"/>, and
/// once its internal retry policy has re-tried, as an <see cref="AggregateException"/> ("Retry failed
/// after N tries…") wrapping one per try. The aggregate is not an <see cref="OperationCanceledException"/>,
/// so <see cref="TimeBox"/> cannot reclassify it, and its message — a paragraph of SDK retry and
/// configuration advice — used to reach the PR as the failure finding (#4).
/// </summary>
public static class ProviderTimeout
{
	/// <summary>
	/// True when <paramref name="e"/> is the SDK timing the call out: a <see cref="TimeoutException"/>
	/// or <see cref="OperationCanceledException"/> anywhere down the <see cref="Exception.InnerException"/>
	/// chain, or an <see cref="AggregateException"/> whose every inner exception is one.
	/// </summary>
	/// <param name="e">What the provider call threw.</param>
	/// <param name="tokenCancelled">Whether the token handed to the call was cancelled. When it was,
	/// the cancellation came from above — the caller tearing the run down, or <see cref="TimeBox"/>'s own
	/// deadline, which reports itself — so it is never this SDK timeout.</param>
	public static bool IsTimeout(Exception? e, bool tokenCancelled) =>
		!tokenCancelled && IsTimeoutShape(e);

	/// <summary>The failure text for a call the SDK timed out after <paramref name="after"/>.</summary>
	public static string Describe(TimeSpan after) => $"review timed out after {after.TotalSeconds:F0}s";

	private static bool IsTimeoutShape(Exception? e) => e switch
	{
		null => false,
		// Every try must have timed out. One that failed some other way (a dropped connection, a 5xx)
		// makes this a mixed failure, and calling it a timeout would hide the more useful cause.
		AggregateException a => a.InnerExceptions.Count > 0 && a.InnerExceptions.All(IsTimeoutShape),
		TimeoutException => true,
		// With the call's own token uncancelled, a cancellation out of the SDK is its network-timeout
		// source firing: the same contract TimeBox applies to a cancellation it did not ask for.
		OperationCanceledException => true,
		_ => IsTimeoutShape(e.InnerException),
	};
}
