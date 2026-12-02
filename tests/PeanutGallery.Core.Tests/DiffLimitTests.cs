using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

/// <summary>
/// GitHub's 406 for a diff over 300 files (#46). The run ends visibly on exactly that refusal and on
/// nothing else, so every other 406 still fails the run.
/// </summary>
public class DiffLimitTests
{
	private const string Head = "aaaaaaaabbbbbbbbccccccccdddddddd11111111";

	private const string TooLargeBody =
		"""{"message":"Sorry, the diff exceeded the maximum number of files (300). Consider using 'List pull requests files' API or locally cloning the repository instead.","errors":[{"resource":"PullRequest","field":"diff","code":"too_large"}],"documentation_url":"https://docs.github.com/rest/pulls/pulls#list-pull-requests-files","status":"406"}""";

	[Fact]
	public void The_documented_too_large_refusal_is_recognised() =>
		Assert.True(DiffLimit.IsTooLarge(406, TooLargeBody));

	[Theory]
	[InlineData(422)]
	[InlineData(404)]
	[InlineData(500)]
	public void The_same_body_on_another_status_is_not_this_case(int status) =>
		Assert.False(DiffLimit.IsTooLarge(status, TooLargeBody));

	[Theory]
	[InlineData("""{"message":"Must accept 'application/json'","documentation_url":"https://docs.github.com"}""")]
	[InlineData("""{"message":"x","errors":[{"code":"invalid"}]}""")]
	[InlineData("""{"message":"too_large","errors":[]}""")]
	[InlineData("""{"errors":"too_large"}""")]
	[InlineData("""{"errors":[{"code":"too_large_ish"}]}""")]
	[InlineData("""["too_large"]""")]
	[InlineData("too_large")]
	[InlineData("<html>Not Acceptable</html>")]
	[InlineData("")]
	[InlineData(null)]
	public void Any_other_406_still_fails_the_run(string? body) =>
		Assert.False(DiffLimit.IsTooLarge(406, body));

	[Fact]
	public void The_notice_upserts_under_its_own_marker()
	{
		var notice = DiffLimit.Notice(Head);

		Assert.Equal(DiffLimit.Marker, CommentSync.MarkerOf(notice));
		Assert.Contains(Sha.Short(Head), notice);
		Assert.Contains("300 files", notice);
	}

	[Fact]
	public void The_gate_does_not_pass_a_review_that_did_not_happen()
	{
		var status = ReviewGate.DiffTooLarge(Head);

		Assert.Equal(CommitState.Error, status.State);
		Assert.Contains(Sha.Short(Head), status.Description);
		Assert.True(status.Description.Length <= CommitStatus.MaxDescription);
	}
}
