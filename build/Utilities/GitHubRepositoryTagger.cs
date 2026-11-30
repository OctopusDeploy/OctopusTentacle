using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

// Never deletes or moves a tag; a re-run for an existing build number cannot lose its tag.
public class GitHubRepositoryTagger : IDisposable
{
    readonly HttpClient httpClient;
    readonly string repository;

    public GitHubRepositoryTagger(string gitHubToken, string repositoryOwner, string repositoryName)
    {
        repository = $"{repositoryOwner}/{repositoryName}";
        httpClient = new HttpClient { BaseAddress = new Uri("https://api.github.com/") };
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", gitHubToken);
        httpClient.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
        httpClient.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        httpClient.DefaultRequestHeaders.Add("User-Agent", "Octopus-Build-System");
    }

    /// <summary>
    /// Creates an annotated tag at the commit. Succeeds without change when the tag already points at the commit,
    /// and throws when the tag points at a different commit.
    /// </summary>
    public async Task EnsureTagExists(string tagName, string commitSha, CancellationToken cancellationToken)
    {
        var existingCommitSha = await GetTaggedCommitSha(tagName, cancellationToken);
        if (existingCommitSha == null)
        {
            var created = await TryCreateTag(tagName, commitSha, cancellationToken);
            if (created)
            {
                Log.Information("Created tag {TagName} at commit {CommitSha}", tagName, commitSha);
                return;
            }

            // Another build created the tag between the lookup and the create.
            existingCommitSha = await GetTaggedCommitSha(tagName, cancellationToken);
        }

        if (string.Equals(existingCommitSha, commitSha, StringComparison.OrdinalIgnoreCase))
        {
            Log.Information("Tag {TagName} already exists at commit {CommitSha}", tagName, commitSha);
            return;
        }

        throw new InvalidOperationException($"Tag {tagName} already exists at commit {existingCommitSha}, not at {commitSha}. Tags are never moved; investigate why the same build number was built from two commits.");
    }

    async Task<string?> GetTaggedCommitSha(string tagName, CancellationToken cancellationToken)
    {
        // The singular "ref" endpoint matches exactly; the plural "refs" endpoint returns prefix matches.
        using var refResponse = await httpClient.GetAsync($"repos/{repository}/git/ref/tags/{tagName}", cancellationToken);
        if (refResponse.StatusCode == HttpStatusCode.NotFound)
            return null;
        await EnsureSuccess(refResponse, $"look up tag {tagName}", cancellationToken);

        var refObject = await ReadObject(refResponse, cancellationToken);
        var type = refObject.GetProperty("type").GetString();
        var sha = refObject.GetProperty("sha").GetString()!;

        // A lightweight tag's ref points at the commit; an annotated tag's ref points at a tag object.
        if (type == "commit")
            return sha;
        if (type != "tag")
            throw new InvalidOperationException($"Tag {tagName} points at a {type}, not a commit or tag object.");

        using var tagResponse = await httpClient.GetAsync($"repos/{repository}/git/tags/{sha}", cancellationToken);
        await EnsureSuccess(tagResponse, $"read tag object for {tagName}", cancellationToken);
        var tagTarget = await ReadObject(tagResponse, cancellationToken);
        return tagTarget.GetProperty("sha").GetString();
    }

    async Task<bool> TryCreateTag(string tagName, string commitSha, CancellationToken cancellationToken)
    {
        using var tagResponse = await httpClient.PostAsJsonAsync(
            $"repos/{repository}/git/tags",
            new { tag = tagName, message = tagName, @object = commitSha, type = "commit" },
            cancellationToken);
        await EnsureSuccess(tagResponse, $"create tag object for {tagName}", cancellationToken);
        var tagObjectSha = (await tagResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken)).GetProperty("sha").GetString();

        using var refResponse = await httpClient.PostAsJsonAsync(
            $"repos/{repository}/git/refs",
            new { @ref = $"refs/tags/{tagName}", sha = tagObjectSha },
            cancellationToken);
        if (refResponse.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            var body = await refResponse.Content.ReadAsStringAsync(cancellationToken);
            if (body.Contains("Reference already exists", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        await EnsureSuccess(refResponse, $"create ref for tag {tagName}", cancellationToken);
        return true;
    }

    static async Task<JsonElement> ReadObject(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        return json.GetProperty("object");
    }

    static async Task EnsureSuccess(HttpResponseMessage response, string action, CancellationToken cancellationToken)
    {
        var requestId = response.Headers.TryGetValues("X-GitHub-Request-Id", out var values) ? values.FirstOrDefault() : null;
        if (response.IsSuccessStatusCode)
        {
            Log.Debug("GitHub API: {Action} returned {StatusCode} (X-GitHub-Request-Id: {RequestId})", action, (int)response.StatusCode, requestId);
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        // GitHub returns 404, not 403, when the token cannot access the repository.
        throw new HttpRequestException($"GitHub API: failed to {action}: {(int)response.StatusCode} {response.ReasonPhrase} (X-GitHub-Request-Id: {requestId}) - {body}");
    }

    public void Dispose() => httpClient.Dispose();
}
