using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PeanutGallery.Core;
using PeanutGallery.Engine;
using Xunit;

namespace PeanutGallery.Engine.Tests;

/// <summary>
/// End to end: a verdict on a title the reviewer never raised is neither shown nor counted (#112).
/// </summary>
public class OwnVerdictsWiringTests
{
    private const string Repo = "acme-api";

    private static readonly RunContext Ctx =
        new("acme/api", 7, "abc1234", "2026-07-27T06:00:00Z", "seedAndAuto");

    private static PeanutConfig Config(CommentMode? comment = null, ConversationPolicy? conversation = null) => new(
        Providers: [new ProviderConfig("openrouter", "https://x", "OPENROUTER_API_KEY")],
        Personas:
        [
            new Persona("architect", "architect", "bugs", ReviewTier.Diff,
                new ModelRef("openrouter", "some/model"), 0.2, "review it"),
        ],
        Repos: [new RepoTarget(Repo, ".")],
        Assignments: [new Assignment("architect", Repo)],
        Verify: false,
        Comment: comment,
        Conversation: conversation);

    private static readonly Diff SampleDiff = Diff.Parse(
        "diff --git a/x.cs b/x.cs\n--- a/x.cs\n+++ b/x.cs\n@@ -1 +1 @@\n-old\n+new\n");

    private static Task<Diff> Delta(ReviewSession _, CancellationToken __) => Task.FromResult(SampleDiff);

    [Fact]
    public async Task A_first_turn_withdrawing_an_unknown_title_shows_nothing_and_records_wd_0()
    {
        var reviewer = new ScriptedReviewer(
            """{"summary":"s","findings":[],"resolved":["another reviewer's finding"],"withdrawn":["another reviewer's finding"]}""");

        var result = await ReviewRunner.RunAsync(
            new ReviewRunRequest(Config(), Repo, "sha1", [], Delta, reviewer));

        var body = result.Personas[0].Body!;
        Assert.DoesNotContain("Withdrawn", body);
        Assert.DoesNotContain("another reviewer's finding", body);

        var metric = Assert.Single(MetricsCollector.From(result, Ctx).Personas);
        Assert.Equal(0, metric.Withdrawn);
        Assert.Equal(0, metric.Resolved);
    }

    [Fact]
    public async Task A_reconciliation_naming_a_title_no_persona_holds_discloses_only_what_came_off()
    {
        var config = Config(CommentMode.Panel, new ConversationPolicy(ConversationMode.Reconcile));
        var reviewer = new ScriptedReviewer(
            """{"summary":"s","findings":[{"title":"null deref","file":"a.cs","line":7,"severity":"major"}]}""",
            """{"withdrawn":["null deref","nobody's finding"],"resolved":["also nobody's"]}""");
        var first = await ReviewRunner.RunAsync(new ReviewRunRequest(config, Repo, "sha1", [], Delta, reviewer));
        var existing = new[]
        {
            new ExistingComment(1, first.RenderedBodies[0], "github-actions", IsBot: true),
            new ExistingComment(100, "that is intentional", "charles8051", IsBot: false),
        };

        var run = await ReviewRunner.RunAsync(new ReviewRunRequest(config, Repo, "sha1", existing, Delta, reviewer));

        var body = run.RenderedBodies[0];
        Assert.Contains("**Withdrawn (author-explained):** null deref\n", body);
        Assert.DoesNotContain("nobody's", body);
    }

    private sealed class ScriptedReviewer(params string[] replies) : IReviewer
    {
        private int _calls;

        public Task<PersonaReview> ReviewAsync(ReviewTask task, CancellationToken ct = default) =>
            Task.FromResult(new PersonaReview(task.Persona, task.Repo, []));

        public Task<ModelReply> CompleteAsync(ReviewRequest request, string repoPath, CancellationToken ct = default)
        {
            var n = Interlocked.Increment(ref _calls);
            return Task.FromResult(ModelReply.Untracked(replies[n - 1 < replies.Length ? n - 1 : replies.Length - 1]));
        }
    }
}
