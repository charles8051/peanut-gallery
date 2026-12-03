using PeanutGallery.Core;
using Xunit;

namespace PeanutGallery.Core.Tests;

public class PullRequestInfoTests
{
	private const string Pull = """
		{
		  "title": "Retry payments",
		  "body": null,
		  "draft": false,
		  "labels": [{ "name": "skip-review" }],
		  "head": { "sha": "h1", "repo": { "full_name": "o/r" } },
		  "base": { "ref": "main", "sha": "b1" }
		}
		""";

	[Fact]
	public void The_base_commit_is_read_alongside_the_base_branch()
	{
		var pull = PullRequestInfo.Parse(Pull);

		Assert.Equal("main", pull.BaseRef);
		Assert.Equal("b1", pull.BaseSha);
	}

	[Fact]
	public void The_other_fields_are_read_as_before()
	{
		var pull = PullRequestInfo.Parse(Pull);

		Assert.Equal("h1", pull.HeadSha);
		Assert.Equal("o/r", pull.HeadRepo);
		Assert.Equal("Retry payments", pull.Title);
		Assert.Equal("", pull.Body);
		Assert.False(pull.IsDraft);
		Assert.Equal(["skip-review"], pull.Labels);
	}
}
