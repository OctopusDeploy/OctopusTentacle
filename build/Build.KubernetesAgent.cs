using System;
using JetBrains.Annotations;
using Nuke.Common;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.Docker;

partial class Build
{
    // Ubuntu 24.04 (Noble)
    const string KubernetesTentacleContainerRuntimeDepsTag = "10.0-noble-chiseled@sha256:60f122b04983d628ade272415da828786a987d929162c9e73c7e7baf6a8c2871";
    
    [PublicAPI]
    Target BuildAndPushKubernetesTentacleContainerImage => _ => _
        .Description("Builds and pushes the kubernetes tentacle multi-arch container image")
        .Executes(() =>
        {
            BuildAndPushOrLoadKubernetesTentacleContainerImage(push: true, load: false, KubernetesTentacleContainerRuntimeDepsTag, "docker.packages.octopushq.com");
        });

    [PublicAPI]
    Target BuildAndLoadLocallyKubernetesTentacleContainerImage => _ => _
        .Description("Builds and loads locally the kubernetes tentacle multi-arch container image")
        .OnlyWhenStatic(() => IsLocalBuild)
        .DependsOn(PackDebianPackage)
        .Executes(() =>
        {
            BuildAndPushOrLoadKubernetesTentacleContainerImage(push: false, load: true, KubernetesTentacleContainerRuntimeDepsTag);
        });

    [PublicAPI]
    Target BuildAndPushForMicrok8sKubernetesTentacleContainerImage => _ => _
        .Description("Builds and loads into microk8s the kubernetes tentacle multi-arch container image")
        .OnlyWhenStatic(() => IsLocalBuild)
        .DependsOn(PackDebianPackage)
        .Executes(() =>
        {
            var host = GetMicrok8sIpAddress();
            const int port = 32000;
            var hostPort = $"{host}:{port}";

            BuildAndPushOrLoadKubernetesTentacleContainerImage(push: true, load: false, KubernetesTentacleContainerRuntimeDepsTag, host: hostPort);
        });

    void BuildAndPushOrLoadKubernetesTentacleContainerImage(bool push, bool load, string runtimeDepsImageTag, string? host = null, string? tagSuffix = null)
    {
        var hostPrefix = host is not null ? $"{host}/" : string.Empty;
        DockerTasks.DockerBuildxBuild(settings =>
        {
            if (DockerBuildxBuilder is not null)
                settings = settings.SetBuilder(DockerBuildxBuilder);

            var dockerfile = "./docker/kubernetes-agent-tentacle/Dockerfile";

            var tag = $"{hostPrefix}octopusdeploy/kubernetes-agent-tentacle:{FullSemVer}";

            if (!string.IsNullOrEmpty(tagSuffix))
            {
                tag += $"-{tagSuffix}";
            }

            settings = settings
                .AddBuildArg($"BUILD_NUMBER={FullSemVer}", $"BUILD_DATE={DateTime.UtcNow:O}", $"RuntimeDepsTag={runtimeDepsImageTag}")
                .SetPlatform(DockerPlatform)
                .SetTag(tag)
                .SetFile(dockerfile)
                .SetPath(RootDirectory)
                .SetPush(push)
                .SetLoad(load);

            return settings;
        });
    }

    string GetMicrok8sIpAddress()
    {
        var microk8sInfoOutput = Multipass.Invoke("info microk8s-vm --format json");
        var microk8sIp = microk8sInfoOutput.StdToJson()["info"]?["microk8s-vm"]?["ipv4"]?[0]?.ToString() ?? "localhost";
        return microk8sIp;
    }
}