using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using TUnit.Engine.Reporters.Html;

namespace TUnit.UnitTests;

public class GitHubPullRequestArtifactPublisherTests
{
    private const string HeadSha = "6dcb09b5b57875f334f61aebed695e2e4193db5e";
    private const string Html = "<!doctype html><p>1 + 1 < 3 \"é\"</p>";
    private const string PullRequestEvent = $$"""{"pull_request":{"number":42,"head":{"sha":"{{HeadSha}}" } } }""";

    [Test]
    public async Task Publishes_Html_Against_The_Pull_Request_Head_Commit()
    {
        using var run = new Run(PullRequestEvent, Created());

        var url = await run.PublishAsync();

        await Assert.That(url).IsEqualTo("https://github.com/owner/repo/pull/42/artifacts/7");
        var request = run.Requests.Single();
        await Assert.That(request.Method).IsEqualTo(HttpMethod.Put);
        await Assert.That(request.Url).IsEqualTo("https://api.github.com/repos/owner/repo/pulls/42/artifacts/build%20My.Tests-linux-net10.0-report");
        await Assert.That(request.Authorization).IsEqualTo("Bearer token");

        using var body = JsonDocument.Parse(request.Body);
        await Assert.That(body.RootElement.GetProperty("type").GetString()).IsEqualTo("embedded_html");
        await Assert.That(body.RootElement.GetProperty("commit_oid").GetString()).IsEqualTo(HeadSha);
        await Assert.That(body.RootElement.GetProperty("body").GetString()).IsEqualTo(Html);
    }

    [Test]
    public async Task Uses_The_Api_And_Server_Of_The_Current_Host()
    {
        using var run = new Run(PullRequestEvent, Created());
        run.Env["GITHUB_API_URL"] = "https://api.example.ghe.com/";
        run.Env["GITHUB_SERVER_URL"] = "https://example.ghe.com/";

        var url = await run.PublishAsync();

        await Assert.That(url).IsEqualTo("https://example.ghe.com/owner/repo/pull/42/artifacts/7");
        await Assert.That(run.Requests.Single().Url).StartsWith("https://api.example.ghe.com/repos/");
    }

    [Test]
    [Arguments("""{"ref":"refs/heads/main"}""")]
    [Arguments("""{"pull_request":null}""")]
    [Arguments("[]")]
    [Arguments("not json")]
    public async Task Sends_Nothing_When_The_Event_Has_No_Pull_Request(string eventPayload)
    {
        using var run = new Run(eventPayload);

        await Assert.That(await run.PublishAsync()).IsNull();
        await Assert.That(run.Requests).IsEmpty();
    }

    [Test]
    [Arguments("GITHUB_TOKEN")]
    [Arguments("GITHUB_EVENT_PATH")]
    [Arguments("GITHUB_REPOSITORY")]
    public async Task Sends_Nothing_When_A_Required_Variable_Is_Missing(string variable)
    {
        using var run = new Run(PullRequestEvent);
        run.Env.Remove(variable);

        await Assert.That(await run.PublishAsync()).IsNull();
        await Assert.That(run.Requests).IsEmpty();
        await Assert.That(run.Output.ToString()).IsEmpty();
    }

    [Test]
    public async Task Retries_Transient_Failures_Until_Published()
    {
        using var run = new Run(
            PullRequestEvent,
            () => throw new HttpRequestException("connection reset"),
            Respond(HttpStatusCode.ServiceUnavailable),
            Created());

        await Assert.That(await run.PublishAsync()).IsNotNull();
        await Assert.That(run.Requests.Count).IsEqualTo(3);
        await Assert.That(run.Delays).IsEquivalentTo([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);
    }

    [Test]
    public async Task Gives_Up_Without_Throwing_After_The_Last_Attempt()
    {
        using var run = new Run(
            PullRequestEvent,
            Enumerable.Repeat(Respond(HttpStatusCode.BadGateway), GitHubPullRequestArtifactPublisher.MaxAttempts).ToArray());

        await Assert.That(await run.PublishAsync()).IsNull();
        await Assert.That(run.Requests.Count).IsEqualTo(GitHubPullRequestArtifactPublisher.MaxAttempts);
        await Assert.That(run.Delays.Count).IsEqualTo(GitHubPullRequestArtifactPublisher.MaxAttempts - 1);
        await Assert.That(run.Output.ToString()).Contains("HTTP 502 (nope)");
    }

    [Test]
    [Arguments(HttpStatusCode.Unauthorized)]
    [Arguments(HttpStatusCode.Forbidden)]
    [Arguments(HttpStatusCode.NotFound)]
    [Arguments(HttpStatusCode.Conflict)]
    [Arguments(HttpStatusCode.RequestEntityTooLarge)]
    public async Task Does_Not_Retry_Permanent_Failures(HttpStatusCode statusCode)
    {
        using var run = new Run(PullRequestEvent, Respond(statusCode, "<html>not json</html>"));

        await Assert.That(await run.PublishAsync()).IsNull();
        await Assert.That(run.Requests.Count).IsEqualTo(1);
        await Assert.That(run.Output.ToString()).StartsWith("Warning:").And.Contains($"HTTP {(int)statusCode}");
    }

    [Test]
    public async Task Missing_Permission_Warning_Names_The_Permission()
    {
        using var run = new Run(PullRequestEvent, Respond(HttpStatusCode.Forbidden));

        await run.PublishAsync();

        await Assert.That(run.Output.ToString()).Contains("pull-requests: write");
    }

    [Test]
    [Arguments("3600")]
    [Arguments("Fri, 31 Dec 9999 23:59:59 GMT")]
    public async Task Caps_The_Delay_Requested_By_The_Server(string retryAfter)
    {
        using var run = new Run(
            PullRequestEvent,
            () =>
            {
                var response = new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("{}") };
                response.Headers.Add("Retry-After", retryAfter);
                return response;
            },
            Created());

        await Assert.That(await run.PublishAsync()).IsNotNull();
        await Assert.That(run.Delays.Single()).IsEqualTo(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task Unreadable_Success_Response_Does_Not_Throw()
    {
        using var run = new Run(PullRequestEvent, Respond(HttpStatusCode.OK, "{}"));

        await Assert.That(await run.PublishAsync()).IsNull();
    }

    [Test]
    public async Task Cancellation_Does_Not_Throw()
    {
        using var run = new Run(PullRequestEvent, Created());

        await Assert.That(await run.PublishAsync(new CancellationToken(canceled: true))).IsNull();
    }

    [Test]
    [Arguments("build", "My.Tests-linux-net10.0-report.html", "build My.Tests-linux-net10.0-report")]
    [Arguments(null, "My.Tests-linux-net10.0-report.html", "My.Tests-linux-net10.0-report")]
    [Arguments("test", "My.Tests (shard 1 of 3)-linux-net10.0-report.html", "test My.Tests shard 1 of 3-linux-net10.0-report")]
    [Arguments("_build", "report+1_.html", "build report1")]
    [Arguments(null, "123.html", "report 123")]
    [Arguments(null, "(+).html", "TUnit report")]
    public async Task Artifact_Names_Follow_The_Api_Rules(string? job, string fileName, string expected)
    {
        await Assert.That(GitHubPullRequestArtifactPublisher.BuildArtifactName(job, fileName)).IsEqualTo(expected);
    }

    [Test]
    public async Task Long_Artifact_Names_Keep_The_Distinguishing_End()
    {
        var name = GitHubPullRequestArtifactPublisher.BuildArtifactName("build", new string('a', 300) + "-linux-net10.0-report.html");

        await Assert.That(name.Length).IsEqualTo(GitHubPullRequestArtifactPublisher.MaxNameLength);
        await Assert.That(name).EndsWith("-linux-net10.0-report");
    }

    [Test]
    public async Task Long_Artifact_Names_Stay_Different_Between_Jobs()
    {
        var fileName = new string('a', 300) + ".html";

        await Assert.That(GitHubPullRequestArtifactPublisher.BuildArtifactName("build", fileName))
            .IsNotEqualTo(GitHubPullRequestArtifactPublisher.BuildArtifactName("test", fileName));
    }

    [Test]
    public async Task Long_Numeric_Artifact_Names_Stay_Within_The_Limit()
    {
        var name = GitHubPullRequestArtifactPublisher.BuildArtifactName(null, new string('1', GitHubPullRequestArtifactPublisher.MaxNameLength) + ".html");

        await Assert.That(name.Length).IsLessThanOrEqualTo(GitHubPullRequestArtifactPublisher.MaxNameLength);
        await Assert.That(name).Contains(" ");
    }

    // GitHub's preview leaves scripts inert; the report's bootstrap only revives the marked ones.
    [Test]
    public async Task Every_Executable_Report_Script_Is_Marked_For_The_Preview_Bootstrap()
    {
        var html = HtmlReportGenerator.GenerateHtml(TestReportData.Build("My.Tests"));

        var scripts = Regex.Matches(html, "^<script[^>]*>", RegexOptions.Multiline)
            .Select(match => match.Value)
            .Where(tag => !tag.Contains("application/octet-stream"))
            .ToArray();

        await Assert.That(scripts).IsNotEmpty();
        await Assert.That(scripts).All(tag => tag.Contains("data-report-script"));
        await Assert.That(html).Contains("querySelectorAll('script[data-report-script]')");
    }

    private static Func<HttpResponseMessage> Created() => Respond(HttpStatusCode.Created, """{"number":7}""");

    private static Func<HttpResponseMessage> Respond(HttpStatusCode statusCode, string body = """{"message":"nope"}""")
        => () => new HttpResponseMessage(statusCode) { Content = new StringContent(body) };

    private sealed record SentRequest(HttpMethod Method, string Url, string? Authorization, string Body);

    /// <summary>A simulated workflow run: its environment, event payload and scripted API responses.</summary>
    private sealed class Run : HttpMessageHandler
    {
        private readonly string _eventPath = Path.Combine(Path.GetTempPath(), $"tunit-event-{Guid.NewGuid():N}.json");
        private readonly Queue<Func<HttpResponseMessage>> _responses;

        public Run(string eventPayload, params Func<HttpResponseMessage>[] responses)
        {
            File.WriteAllText(_eventPath, eventPayload);
            _responses = new Queue<Func<HttpResponseMessage>>(responses);
            Env = new Dictionary<string, string>
            {
                ["GITHUB_EVENT_PATH"] = _eventPath,
                ["GITHUB_REPOSITORY"] = "owner/repo",
                ["GITHUB_TOKEN"] = "token",
                ["GITHUB_JOB"] = "build",
            };
        }

        public Dictionary<string, string> Env { get; }

        public List<SentRequest> Requests { get; } = [];

        public List<TimeSpan> Delays { get; } = [];

        public StringWriter Output { get; } = new();

        public async Task<string?> PublishAsync(CancellationToken cancellationToken = default)
        {
            using var client = new HttpClient(this, disposeHandler: false);
            return await GitHubPullRequestArtifactPublisher.TryPublishAsync(
                Html,
                "My.Tests-linux-net10.0-report.html",
                key => Env.GetValueOrDefault(key),
                cancellationToken,
                client,
                (duration, _) =>
                {
                    Delays.Add(duration);
                    return Task.CompletedTask;
                },
                Output);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(new SentRequest(
                request.Method,
                request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization?.ToString(),
                await request.Content!.ReadAsStringAsync(cancellationToken)));
            return _responses.Dequeue()();
        }

        protected override void Dispose(bool disposing)
        {
            File.Delete(_eventPath);
            base.Dispose(disposing);
        }
    }
}
