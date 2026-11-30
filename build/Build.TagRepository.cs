using System.Threading;
using JetBrains.Annotations;
using Nuke.Common;

partial class Build
{
    [ParameterFromPasswordStore(Name = "GitHub_ReleaseProcess_AccessToken", SecretReference = "op://Tentacle Secrets for Tests/GitHub Release Process Access Token/API Credentials/API Token"), Secret]
    readonly string? GitHubToken;

    [Parameter(Name = "BUILD_NUMBER")] readonly string? TeamCityBuildNumber;
    [Parameter(Name = "BUILD_VCS_NUMBER")] readonly string? TeamCityCommitSha;

    [PublicAPI("Called by TeamCity")]
    Target TagRepository => _ => _
        .Description("Tags the commit with the build number on GitHub.")
        .Requires(() => GitHubToken)
        .Requires(() => TeamCityBuildNumber)
        .Requires(() => TeamCityCommitSha)
        .Executes(async () =>
        {
            using var tagger = new GitHubRepositoryTagger(GitHubToken!, "OctopusDeploy", "OctopusTentacle");
            await tagger.EnsureTagExists(TeamCityBuildNumber!, TeamCityCommitSha!, CancellationToken.None);
        });
}
