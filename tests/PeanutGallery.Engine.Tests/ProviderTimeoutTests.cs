using System;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using OpenAI;
using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Engine.Tests;

public class ProviderTimeoutTests
{
	// The SDK's per-try network-timeout exception: a TaskCanceledException carrying its advice, with
	// the transport's own cancellation inside.
	private static TaskCanceledException SdkTry() =>
		new("The operation was cancelled because it exceeded the configured timeout of 0:10:30. "
			+ "Network timeout can be adjusted in ClientOptions.NetworkTimeout.",
			new TaskCanceledException("A task was canceled."));

	// What the SDK's retry policy throws once more than one try has failed.
	private static AggregateException SdkRetried(params Exception[] tries) =>
		new("Retry failed after " + tries.Length + " tries. Retry settings can be adjusted in "
			+ "ClientOptions.Retry or by configuring a custom retry policy.", tries);

	public static TheoryData<Exception> TimeoutShapes() => new()
	{
		SdkTry(),
		SdkRetried(SdkTry(), SdkTry(), SdkTry(), SdkTry()),
		SdkRetried(new TaskCanceledException("t", new TimeoutException("exceeded"))),
		SdkRetried(new OperationCanceledException(), new TimeoutException()),
		new TimeoutException("exceeded"),
		new OperationCanceledException(),
		// An aggregate nested inside some other wrapper is still the same timeout.
		new HttpRequestException("send failed", SdkRetried(SdkTry(), SdkTry())),
		new AggregateException(SdkRetried(SdkTry(), SdkTry())),
	};

	[Theory]
	[MemberData(nameof(TimeoutShapes))]
	public void The_sdk_timing_the_call_out_is_a_timeout(Exception e) =>
		Assert.True(ProviderTimeout.IsTimeout(e, tokenCancelled: false));

	[Theory]
	[MemberData(nameof(TimeoutShapes))]
	public void A_cancellation_from_above_is_never_a_timeout(Exception e) =>
		// The caller tearing the run down, or TimeBox's own deadline: neither is the SDK's timeout, and
		// TimeBox must still see the cancellation to tell those two apart.
		Assert.False(ProviderTimeout.IsTimeout(e, tokenCancelled: true));

	public static TheoryData<Exception> OtherShapes() => new()
	{
		new InvalidOperationException("missing API key"),
		new HttpRequestException("connection reset", new IOException("reset")),
		new ClientResultException("server error"),
		// One try timed out, another lost its connection: report the mixed failure as it is.
		SdkRetried(SdkTry(), new IOException("reset")),
		SdkRetried(new HttpRequestException("reset"), SdkTry()),
		new AggregateException(),
	};

	[Theory]
	[MemberData(nameof(OtherShapes))]
	public void Other_failures_are_not_timeouts(Exception e) =>
		Assert.False(ProviderTimeout.IsTimeout(e, tokenCancelled: false));

	[Fact]
	public void Null_is_not_a_timeout() =>
		Assert.False(ProviderTimeout.IsTimeout(null, tokenCancelled: false));

	[Fact]
	public void The_message_states_the_timeout_and_nothing_else() =>
		Assert.Equal("review timed out after 630s", ProviderTimeout.Describe(TimeSpan.FromSeconds(630)));

	// A transport that never answers: the only way out is the SDK's network-timeout cancellation.
	private sealed class Hung : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
		{
			await Task.Delay(Timeout.Infinite, ct);
			throw new InvalidOperationException("unreachable");
		}
	}

	[Fact]
	public async Task The_call_boundary_reports_the_real_sdk_timeout_cleanly()
	{
		// Through the real OpenAI pipeline, so an SDK upgrade that changes the shape fails here. The
		// network timeout and retry delay are tiny; the outcome does not depend on them, because the
		// hung transport can only end by the SDK's own timeout cancelling it.
		TimeSpan? configured = null;
		var reviewer = new ChatClientReviewer(
			[new ProviderConfig("openrouter", "https://example.invalid/v1", "PG_TEST_KEY")],
			_ => "k",
			perCallTimeout: TimeSpan.FromSeconds(60),
			maxAttempts: 1,
			clientFactory: (_, _, _, networkTimeout) =>
			{
				configured = networkTimeout;
				return new OpenAIClient(
						new ApiKeyCredential("k"),
						new OpenAIClientOptions
						{
							Endpoint = new Uri("https://example.invalid/v1"),
							NetworkTimeout = TimeSpan.FromMilliseconds(50),
							RetryPolicy = new ClientRetryPolicy(maxRetries: 1),
							Transport = new HttpClientPipelineTransport(new HttpClient(new Hung())),
						})
					.GetChatClient("m")
					.AsIChatClient();
			});

		var e = await Assert.ThrowsAsync<TimeoutException>(() => reviewer.CompleteAsync(
			new ReviewRequest(
				new ModelRef("openrouter", "m"),
				0.2,
				ReviewTier.Diff,
				[new Message(PeanutGallery.Core.ChatRole.User, "review this")]),
			repoPath: "."));

		// The SDK's own exception, retry advice and all, is kept for diagnosis but not shown.
		Assert.IsType<AggregateException>(e.InnerException);
		Assert.Equal(ProviderTimeout.Describe(configured!.Value), e.Message);
		Assert.True(TransientFailure.IsRetryable(e));
	}
}
