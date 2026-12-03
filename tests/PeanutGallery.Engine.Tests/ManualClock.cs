using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PeanutGallery.Engine.Tests;

/// <summary>
/// A clock that moves only when the test calls <see cref="Advance"/>. Timers fire synchronously
/// inside <see cref="Advance"/>, so whatever a timer cancels is cancelled by the time it returns.
/// The monotonic timestamp moves only with <see cref="Advance"/>; <see cref="SetWallClock"/> moves
/// the wall clock alone, as a system time correction does.
/// </summary>
internal sealed class ManualClock : TimeProvider
{
	private readonly object _gate = new();
	private readonly List<Timer> _timers = [];
	private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
	private TimeSpan _elapsed;

	/// <summary>Due times, relative to the clock's start, of every timer that has fired.</summary>
	public List<TimeSpan> Fired { get; } = [];

	private TimeSpan Elapsed => _elapsed;

	public override long TimestampFrequency => TimeSpan.TicksPerSecond;

	public override long GetTimestamp()
	{
		lock (_gate)
		{
			return _elapsed.Ticks;
		}
	}

	/// <summary>Moves the wall clock without moving the timestamp or firing any timer.</summary>
	public void SetWallClock(TimeSpan by)
	{
		lock (_gate)
		{
			_now += by;
		}
	}

	public override DateTimeOffset GetUtcNow()
	{
		lock (_gate)
		{
			return _now;
		}
	}

	public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
	{
		var timer = new Timer(this, callback, state);
		timer.Change(dueTime, period);
		return timer;
	}

	public void Advance(TimeSpan by)
	{
		List<Timer> due;
		lock (_gate)
		{
			_now += by;
			_elapsed += by;
			due = _timers.Where(t => t.Due <= Elapsed).OrderBy(t => t.Due).ToList();
			foreach (var t in due)
			{
				_timers.Remove(t);
				Fired.Add(t.Due);
			}
		}

		foreach (var t in due)
		{
			t.Fire();
		}
	}

	private sealed class Timer(ManualClock clock, TimerCallback callback, object? state) : ITimer
	{
		public TimeSpan Due { get; private set; }

		public void Fire() => callback(state);

		public bool Change(TimeSpan dueTime, TimeSpan period)
		{
			lock (clock._gate)
			{
				clock._timers.Remove(this);
				if (dueTime != Timeout.InfiniteTimeSpan)
				{
					Due = clock.Elapsed + dueTime;
					clock._timers.Add(this);
				}
			}

			return true;
		}

		public void Dispose()
		{
			lock (clock._gate)
			{
				clock._timers.Remove(this);
			}
		}

		public ValueTask DisposeAsync()
		{
			Dispose();
			return ValueTask.CompletedTask;
		}
	}
}
