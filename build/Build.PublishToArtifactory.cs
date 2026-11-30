using System;
using System.Linq;
using System.Threading;
using JetBrains.Annotations;
using Nuke.Common;
using Nuke.Common.IO;
using Serilog;

partial class Build
{
    [Parameter(Name = "ARTIFACTORY_UPLOAD_URL")] readonly string? ArtifactoryUploadUrl;
    [Parameter(Name = "ARTIFACTORY_UPLOAD_USERNAME")] readonly string? ArtifactoryUploadUsername;
    [Parameter(Name = "ARTIFACTORY_UPLOAD_PASSWORD"), Secret] readonly string? ArtifactoryUploadPassword;

    // Folder under _artifacts => Artifactory repository and path.
    static readonly (string Folder, string RemoteDirectory)[] ArtifactoryDestinations =
    [
        ("chocolatey", "chocolatey/"),
        ("deb", "deb/"),
        ("msi", "msi/"),
        ("nuget", "nuget/OctopusTentacle/"),
        ("rpm", "rpm/"),
        ("zip", "zip/"),
    ];

    [PublicAPI("Called by TeamCity")]
    Target PublishToArtifactory => _ => _
        .Description("Uploads the packages in _artifacts to Artifactory, skipping files that are already there with the same contents.")
        .Requires(() => ArtifactoryUploadUrl)
        .Requires(() => ArtifactoryUploadUsername)
        .Requires(() => ArtifactoryUploadPassword)
        .Executes(async () =>
        {
            using var uploader = new ArtifactoryUploader(ArtifactoryUploadUrl!, ArtifactoryUploadUsername!, ArtifactoryUploadPassword!);
            var uploaded = 0;
            var alreadyExisted = 0;

            foreach (var (folder, remoteDirectory) in ArtifactoryDestinations)
            {
                foreach (var file in (ArtifactsDirectory / folder).GlobFiles("*").OrderBy(f => f.Name))
                {
                    var outcome = await uploader.Upload(file, remoteDirectory + file.Name, CancellationToken.None);
                    if (outcome == ArtifactoryUploader.Outcome.Uploaded)
                        uploaded++;
                    else
                        alreadyExisted++;
                }
            }

            if (uploaded + alreadyExisted == 0)
                throw new Exception($"No files found under {ArtifactsDirectory} to upload");

            Log.Information("Uploaded {Uploaded} file(s); {AlreadyExisted} already existed with the same contents", uploaded, alreadyExisted);
        });
}
