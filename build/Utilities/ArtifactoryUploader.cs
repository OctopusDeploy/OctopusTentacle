using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nuke.Common.IO;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.Docker;
using Serilog;

// Never overwrites a file: a re-run uploads only what is missing and fails if Artifactory holds different contents.
public class ArtifactoryUploader : IDisposable
{
    readonly string artifactoryUrl;
    readonly string username;
    readonly string password;
    readonly HttpClient httpClient;

    public ArtifactoryUploader(string artifactoryUrl, string username, string password)
    {
        this.artifactoryUrl = artifactoryUrl.TrimEnd('/');
        this.username = username;
        this.password = password;

        httpClient = new HttpClient { BaseAddress = new Uri(this.artifactoryUrl + "/") };
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
    }

    public enum Outcome
    {
        Uploaded,
        AlreadyExists
    }

    /// <param name="remotePath">Repository and path, e.g. <c>deb/tentacle_1.0.0_amd64.deb</c>.</param>
    public async Task<Outcome> Upload(AbsolutePath localFile, string remotePath, CancellationToken cancellationToken)
    {
        using var existing = await httpClient.GetAsync($"api/storage/{remotePath}", cancellationToken);

        if (existing.StatusCode == HttpStatusCode.NotFound)
        {
            Log.Information("Uploading {LocalFile} to {RemotePath}", localFile.Name, remotePath);
            DockerTasks.DockerRun(x => x
                .SetImage("docker.packages.octopushq.com/octopusdeploy/tool-containers/tool-jfrog-cli")
                .SetVolume($"{localFile.Parent}:/work")
                .SetCommand("jf")
                .SetArgs("rt", "u", $"/work/{localFile.Name}", remotePath, $"--url={artifactoryUrl}", $"--user={username}", $"--password={password}", "--fail-no-op")
                .AddProcessRedactedSecrets(password)
                .When(_ => RuntimeInformation.OSArchitecture == Architecture.Arm64, x => x.SetPlatform("linux/arm64"))
                .When(_ => RuntimeInformation.OSArchitecture == Architecture.X64, x => x.SetPlatform("linux/amd64"))
                .SetRm(true));
            return Outcome.Uploaded;
        }

        if (existing.StatusCode != HttpStatusCode.OK)
        {
            var body = await existing.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"Artifactory: failed to check {remotePath}: {(int)existing.StatusCode} {existing.ReasonPhrase} - {body}");
        }

        var checksums = (await existing.Content.ReadFromJsonAsync<JsonElement>(cancellationToken)).GetProperty("checksums");
        if (!checksums.TryGetProperty("sha256", out var sha256Element))
            throw new InvalidOperationException($"{remotePath} already exists in Artifactory but has no SHA-256 recorded to compare against");
        var remoteSha256 = sha256Element.GetString();
        var localSha256 = await ComputeSha256(localFile, cancellationToken);
        if (!string.Equals(remoteSha256, localSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{remotePath} already exists in Artifactory with different contents (SHA-256 {remoteSha256}, local {localSha256}). Files are never overwritten; investigate why the same version was built twice with different output.");

        Log.Information("{RemotePath} already exists with the same contents", remotePath);
        return Outcome.AlreadyExists;
    }

    static async Task<string> ComputeSha256(AbsolutePath path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    public void Dispose() => httpClient.Dispose();
}
