using System.IO.Compression;
using JetBrains.Annotations;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tools.DotNet;
using static Nuke.Common.Tools.DotNet.DotNetTasks;

partial class Build
{
    const string NukeBuildRuntime = "linux-x64";

    // Lets later stages run targets without a checkout. Extract the zip into the working directory and run `./nukebuild/_build --target <name> --skip`.
    [PublicAPI]
    Target PublishNukeBuild => _ => _
        .Description("Publishes this build as a self-contained executable, zipped with the .nuke folder.")
        .After(Clean)
        .Executes(() =>
        {
            var stagingDirectory = BuildDirectory / "nukebuild";
            stagingDirectory.CreateOrCleanDirectory();

            DotNetPublish(p => p
                .SetProject(RootDirectory / "build" / "_build.csproj")
                .SetConfiguration("Release")
                .SetRuntime(NukeBuildRuntime)
                .EnableSelfContained()
                .EnablePublishSingleFile()
                .SetProperty("EnableCompressionInSingleFile", true)
                .SetOutput(stagingDirectory / "nukebuild"));

            (RootDirectory / ".nuke" / "parameters.json").CopyToDirectory(stagingDirectory / ".nuke");

            var zipFile = ArtifactsDirectory / "nukebuild" / $"nukebuild.{NukeBuildRuntime}.zip";
            zipFile.Parent.CreateDirectory();
            zipFile.DeleteFile();
            ZipFile.CreateFromDirectory(stagingDirectory, zipFile);
        });
}
