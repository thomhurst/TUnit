using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TUnit.Engine.Configuration;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Reporters.Html;

/// <summary>
/// Publishes the HTML report as a GitHub pull request artifact, which GitHub renders on the pull
/// request's Artifacts tab. Not to be confused with workflow artifacts (<see cref="GitHubArtifactUploader"/>).
/// </summary>
/// <remarks>
/// Best effort: every failure is reported as a console message and never thrown, so a run's result
/// cannot depend on it. See https://docs.github.com/en/rest/pulls/artifacts.
/// </remarks>
internal static class GitHubPullRequestArtifactPublisher
{
    internal const int MaxAttempts = 3;
    // The REST API rejects longer names.
    internal const int MaxNameLength = 231;

    private const string ApiVersion = "2026-03-10";
    private const string DocsUrl = "https://tunit.dev/docs/guides/html-report#publishing-the-report-to-the-pull-request";

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);
    // Bounds all attempts together, so an unresponsive API cannot hold up the end of the run.
    private static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(30);

    private static readonly HttpClient SharedHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <returns>The artifact's page on the pull request, or <see langword="null"/> when nothing was published.</returns>
    internal static async Task<string?> TryPublishAsync(
        string html,
        string reportFileName,
        Func<string, string?> getEnv,
        CancellationToken cancellationToken,
        HttpClient? httpClient = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TextWriter? output = null)
    {
        // Console.Out is intercepted into per-session log sinks, which are gone once the session
        // finishes, so anything written there at this point would never be seen.
        output ??= StandardOutConsoleInterceptor.DefaultOut;

        try
        {
            if (getEnv(EnvironmentConstants.GitHubRepository) is not { Length: > 0 } repository
                || getEnv(EnvironmentConstants.GitHubToken) is not { Length: > 0 } token
                || ReadPullRequest(getEnv(EnvironmentConstants.GitHubEventPath)) is not { } pullRequest)
            {
                return null;
            }

            var apiUrl = TrimmedOrDefault(getEnv(EnvironmentConstants.GitHubApiUrl), EnvironmentConstants.GitHubDefaultApiUrl);
            var name = BuildArtifactName(getEnv(EnvironmentConstants.GitHubJob), reportFileName);
            var pullNumber = pullRequest.Number.ToString(CultureInfo.InvariantCulture);
            var requestUrl = $"{apiUrl}/repos/{repository}/pulls/{pullNumber}/artifacts/{Uri.EscapeDataString(name)}";

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TotalTimeout);

            var artifactNumber = await PutWithRetryAsync(
                httpClient ?? SharedHttpClient,
                requestUrl,
                token,
                BuildRequestBody(html, pullRequest.HeadSha),
                delay ?? Task.Delay,
                output,
                timeout.Token);

            if (artifactNumber is null)
            {
                return null;
            }

            var serverUrl = TrimmedOrDefault(getEnv(EnvironmentConstants.GitHubServerUrl), EnvironmentConstants.GitHubDefaultServerUrl);
            var url = $"{serverUrl}/{repository}/pull/{pullNumber}/artifacts/{artifactNumber.Value.ToString(CultureInfo.InvariantCulture)}";
            output.WriteLine($"HTML report published to the pull request: {url}");
            return url;
        }
        catch (OperationCanceledException)
        {
            output.WriteLine("Warning: Publishing the HTML report to the pull request was cancelled or timed out");
            return null;
        }
        catch (Exception ex)
        {
            output.WriteLine($"Warning: Failed to publish the HTML report to the pull request: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Reads the pull request from the workflow's event payload. GITHUB_SHA is not usable here: on
    /// pull request events it is the temporary merge commit, not the head commit artifacts belong to.
    /// </summary>
    private static (long Number, string? HeadSha)? ReadPullRequest(string? eventPath)
    {
        if (string.IsNullOrEmpty(eventPath) || !File.Exists(eventPath))
        {
            return null;
        }

        using var stream = File.OpenRead(eventPath!);
        using var payload = JsonDocument.Parse(stream);

        if (payload.RootElement.ValueKind != JsonValueKind.Object
            || !payload.RootElement.TryGetProperty("pull_request", out var pullRequest)
            || pullRequest.ValueKind != JsonValueKind.Object
            || !pullRequest.TryGetProperty("number", out var number)
            || !number.TryGetInt64(out var pullNumber))
        {
            return null;
        }

        var headSha = pullRequest.TryGetProperty("head", out var head)
                      && head.ValueKind == JsonValueKind.Object
                      && head.TryGetProperty("sha", out var sha)
            ? sha.GetString()
            : null;

        return (pullNumber, headSha);
    }

    /// <summary>
    /// Builds a name that is the same on every run, so a new push adds a version to the existing
    /// artifact, and that differs between jobs, so jobs running the same suite don't replace each other.
    /// </summary>
    internal static string BuildArtifactName(string? job, string reportFileName)
    {
        var stem = Path.GetFileNameWithoutExtension(reportFileName);
        var raw = string.IsNullOrEmpty(job) ? stem : $"{job} {stem}";

        var builder = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            if (char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_')
            {
                builder.Append(c);
            }
        }

        // Names must start and end with a letter or number.
        var name = builder.ToString().Trim(' ', '.', '-', '_');

        if (name.Length == 0)
        {
            return "TUnit report";
        }

        // The API reads an all-digit name as an artifact number.
        if (name.All(static c => c is >= '0' and <= '9'))
        {
            name = $"report {name}";
        }

        if (name.Length <= MaxNameLength)
        {
            return name;
        }

        // Keep the end, which holds the operating system and framework, and stand a hash in for the
        // rest, so that names differing only in the part cut off (such as the job) stay different.
        var hash = ShortHash(name);
        return $"{hash} {name.Substring(name.Length - (MaxNameLength - hash.Length - 1))}";
    }

    private static string ShortHash(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
#if NET
        return Convert.ToHexStringLower(SHA256.HashData(bytes).AsSpan(0, 4));
#else
        using var sha256 = SHA256.Create();
        return BitConverter.ToString(sha256.ComputeHash(bytes), 0, 4).Replace("-", "").ToLowerInvariant();
#endif
    }

    private static byte[] BuildRequestBody(string html, string? commitSha)
    {
        using var stream = new MemoryStream();
        // The default encoder would escape every '<', '>' and '+', inflating the HTML for no benefit:
        // this JSON is only ever an API request body, never embedded in a page.
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "embedded_html");
            if (!string.IsNullOrEmpty(commitSha))
            {
                writer.WriteString("commit_oid", commitSha);
            }
            writer.WriteString("body", html);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static async Task<long?> PutWithRetryAsync(
        HttpClient httpClient,
        string requestUrl,
        string token,
        byte[] body,
        Func<TimeSpan, CancellationToken, Task> delay,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            string failure;
            var retryDelay = TimeSpan.FromSeconds(attempt);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Put, requestUrl);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                request.Headers.UserAgent.Add(new ProductInfoHeaderValue("TUnit", null));
                request.Headers.Add("X-GitHub-Api-Version", ApiVersion);
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

                using var response = await httpClient.SendAsync(request, cancellationToken);
                var responseBody = await response.Content.ReadAsStringAsync(
#if NET
                    cancellationToken
#endif
                );

                if (response.IsSuccessStatusCode)
                {
                    using var artifact = JsonDocument.Parse(responseBody);
                    return artifact.RootElement.GetProperty("number").GetInt64();
                }

                failure = DescribeFailure(response.StatusCode, responseBody);

                if (!GitHubArtifactUploader.IsRetryable((int)response.StatusCode))
                {
                    output.WriteLine($"Warning: Could not publish the HTML report to the pull request: {failure}");
                    return null;
                }

                // Retry-After is either a number of seconds or a date.
                var retryAfter = response.Headers.RetryAfter;
                if ((retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow) is { } requested && requested > retryDelay)
                {
                    retryDelay = requested < MaxRetryDelay ? requested : MaxRetryDelay;
                }
            }
            catch (HttpRequestException ex)
            {
                failure = ex.Message;
            }

            if (attempt == MaxAttempts)
            {
                output.WriteLine($"Warning: Could not publish the HTML report to the pull request after {MaxAttempts} attempts: {failure}");
                return null;
            }

            await delay(retryDelay, cancellationToken);
        }
    }

    private static string DescribeFailure(HttpStatusCode statusCode, string responseBody)
    {
        var description = $"HTTP {(int)statusCode}";

        try
        {
            using var error = JsonDocument.Parse(responseBody);
            if (error.RootElement.ValueKind == JsonValueKind.Object
                && error.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                description += $" ({message.GetString()})";
            }
        }
        catch (JsonException)
        {
            // Not a GitHub API error body (for example a proxy's HTML page): the status has to do.
        }

        return statusCode switch
        {
            HttpStatusCode.Forbidden =>
                $"{description}. The token needs the 'pull-requests: write' permission, which runs for pull requests from forks don't get. See {DocsUrl}",
            HttpStatusCode.NotFound =>
                $"{description}. Pull request artifacts may not be available on this GitHub host or repository",
            _ => description,
        };
    }

    private static string TrimmedOrDefault(string? url, string defaultUrl)
        => string.IsNullOrEmpty(url) ? defaultUrl : url!.TrimEnd('/');
}
