using System.Diagnostics;
using System.Reflection;
using System.Text;
using Octopus.Client.Model;
using Octopus.Tentacle.CommonTestUtils;
using Octopus.Tentacle.CommonTestUtils.Logging;
using Octopus.Tentacle.Kubernetes.Tests.Integration.Support;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Kubernetes.Tests.Integration.Setup;

public class KubernetesAgentInstaller : IDisposable
{
    //This is the DNS of the localhost Kubernetes Server we add to the cluster in the KubernetesClusterInstaller.SetLocalhostRouting()
    const string LocalhostKubernetesServiceDns = "dockerhost.default.svc.cluster.local";
    const string ArtifactoryAgentOciRepository = "oci://docker.packages.octopushq.com/kubernetes-agent";

    readonly string helmExePath;
    readonly string kubeCtlExePath;
    readonly TemporaryDirectory temporaryDirectory;
    readonly ILogger logger;
    readonly bool useNfsStorage;
    readonly string kubeConfigPath;

    bool isAgentInstalled;

    public KubernetesAgentInstaller(TemporaryDirectory temporaryDirectory, string helmExePath, string kubeCtlExePath, string kubeConfigPath, ILogger logger, bool useNfsStorage = false)
    {
        this.temporaryDirectory = temporaryDirectory;
        this.helmExePath = helmExePath;
        this.kubeCtlExePath = kubeCtlExePath;
        this.kubeConfigPath = kubeConfigPath;
        this.logger = logger;
        this.useNfsStorage = useNfsStorage;

        AgentName = Guid.NewGuid().ToString("N") + "f823g789fwgh39dfsadfarh239r8923fh8923fh389whrf8923hf89239h8";
    }

    public string AgentName { get; }

    public string Namespace => $"octopus-agent-{AgentName}";

    public Uri SubscriptionId { get; } = PollingSubscriptionId.Generate();

    public async Task<string> InstallAgent(int listeningPort, string? tentacleImageAndTag, IDictionary<string, string?> customValues)
    {
        var valuesFilePath = await WriteValuesFile(listeningPort);
        var nfsValuesFilePath = useNfsStorage ? await WriteNfsValuesFile() : null;
        var arguments = BuildAgentInstallArguments(valuesFilePath, nfsValuesFilePath, tentacleImageAndTag);
        arguments  = $"{arguments} {ToHelmCommandArgs(customValues)}";

        var sw = new Stopwatch();
        sw.Restart();

        var sb = new StringBuilder();
        var sprLogger = new LoggerConfiguration()
            .WriteTo.Logger(logger)
            .WriteTo.StringBuilder(sb)
            .MinimumLevel.Debug()
            .CreateLogger();

        var exitCode = await SilentProcessRunner.ExecuteCommandAsync(
            helmExePath,
            arguments,
            temporaryDirectory.DirectoryPath,
            sprLogger.Debug,
            sprLogger.Information,
            sprLogger.Error,
            cancel: CancellationToken.None);

        sw.Stop();

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"Failed to install Kubernetes Agent via Helm. Logs: {sb}");
        }

        isAgentInstalled = true;

        var thumbprint = await GetAgentThumbprint();

        logger.Information("Agent certificate thumbprint: {Thumbprint:l}", thumbprint);

        return thumbprint;
    }


    string ToHelmCommandArgs(IDictionary<string, string?> customValues)
    {
        return string.Join(' ', customValues.Select(kv =>
        {
            var value = kv.Value is not null ? $"\"{kv.Value}\"" : "null";
            return $"--set {kv.Key}={value}";
        }));
    }

    async Task<string> WriteValuesFile(int listeningPort)
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStreamFromPartialName("agent-values.yaml"));

        var valuesFile = await reader.ReadToEndAsync();

        var serverCommsAddress = $"https://{LocalhostKubernetesServiceDns}:{listeningPort}";

        var configMapData = $@"
        Octopus.Home: /octopus
        Tentacle.Deployment.ApplicationDirectory: /octopus/Applications
        Tentacle.Communication.TrustedOctopusServers: >-
          [{{""Thumbprint"":""{TestCertificates.ServerPublicThumbprint}"",""CommunicationStyle"":{(int)CommunicationStyle.TentacleActive},""Address"":""{serverCommsAddress}"",""Squid"":null,""SubscriptionId"":""{SubscriptionId}""}}]
        Tentacle.Services.IsRegistered: 'true'
        Tentacle.Services.NoListen: 'true'";

        valuesFile = valuesFile
            .Replace("#{TargetName}", AgentName)
            .Replace("#{ServerCommsAddress}", serverCommsAddress)
            .Replace("#{ConfigMapData}", configMapData);

        var valuesFilePath = Path.Combine(temporaryDirectory.DirectoryPath, "agent-values.yaml");
        await File.WriteAllTextAsync(valuesFilePath, valuesFile, Encoding.UTF8);

        return valuesFilePath;
    }
    
    async Task<string> WriteNfsValuesFile()
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStreamFromPartialName("agent-nfs-values.yaml"));
        var valuesFile = await reader.ReadToEndAsync();
        var valuesFilePath = Path.Combine(temporaryDirectory.DirectoryPath, "agent-nfs-values.yaml");
        await File.WriteAllTextAsync(valuesFilePath, valuesFile, Encoding.UTF8);

        return valuesFilePath;
    }

    string BuildAgentInstallArguments(string valuesFilePath, string? nfsValuesFilePath, string? tentacleImageAndTag)
    {
        var chartVersion = GetChartVersion();
        var args = new[]
        {
            "upgrade",
            "--install",
            "--atomic",
            "--timeout \"2m30s\"",
            $"-f \"{valuesFilePath}\"",
            nfsValuesFilePath is not null ? $"-f \"{nfsValuesFilePath}\"" : null,
            GetImageAndRepository(tentacleImageAndTag),
            $"--version \"{chartVersion}\"",
            "--create-namespace",
            NamespaceFlag,
            KubeConfigFlag,
            AgentName,
            ArtifactoryAgentOciRepository
        };

        return string.Join(" ", args.WhereNotNull());
    }

    static string GetChartVersion()
    {
        var customHelmChartVersion = Environment.GetEnvironmentVariable("KubernetesIntegrationTests_HelmChartVersion");
        
        return !string.IsNullOrWhiteSpace(customHelmChartVersion) ? customHelmChartVersion : "3.*.*";
    }

    static string? GetImageAndRepository(string? tentacleImageAndTag)
    {
        if (tentacleImageAndTag is null)
            return null;

        var parts = tentacleImageAndTag.Split(':',2,StringSplitOptions.TrimEntries);
        var repo = parts[0];
        var tag = parts[1];

        return $"--set agent.image.repository=\"{repo}\" --set agent.image.tag=\"{tag}\"";
    }

    async Task<string> GetAgentThumbprint()
    {
        var maxAttempts = 30;

        string? thumbprint = null;
        var attempt = 0;
        do
        {
            var sb = new StringBuilder();
            var sprLogger = new LoggerConfiguration()
                .WriteTo.Logger(logger)
                .WriteTo.StringBuilder(sb)
                .MinimumLevel.Debug()
                .CreateLogger();
            
            var exitCode = await SilentProcessRunner.ExecuteCommandAsync(
                kubeCtlExePath,
                //get the generated thumbprint from the config map
                $"get cm tentacle-config --namespace {Namespace} --kubeconfig=\"{kubeConfigPath}\" -o \"jsonpath={{.data['Tentacle\\.CertificateThumbprint']}}\"",
                temporaryDirectory.DirectoryPath,
                sprLogger.Debug,
                x =>
                {
                    sprLogger.Information(x);
                    thumbprint = x;
                },
                sprLogger.Error,
                cancel: CancellationToken.None);

            if (exitCode != 0)
            {
                logger.Error("Failed to load thumbprint. Exit code {ExitCode}", exitCode);
                throw new InvalidOperationException($"Failed to load thumbprint. ExitCode: {exitCode}, Logs: {sb}");
            }

            if (thumbprint is not null)
            {
                return thumbprint;
            }

            if (attempt == maxAttempts)
            {
                break;
            }

            attempt++;
            await Task.Delay(TimeSpan.FromSeconds(2));
        } while (thumbprint is null);

        throw new InvalidOperationException($"Failed to load the generated thumbprint after {maxAttempts} attempts");
    }

    string NamespaceFlag => $"--namespace \"{Namespace}\"";
    string KubeConfigFlag => $"--kubeconfig \"{kubeConfigPath}\"";

    public void Dispose()
    {
        if (isAgentInstalled)
        {
            var uninstallArgs = string.Join(" ",
                "uninstall",
                KubeConfigFlag,
                NamespaceFlag,
                AgentName);

            // Why this is sync: IDisposable.Dispose() must return sync.
            //
            // Why blocking on the async call is safe: this only runs under NUnit,
            // which dispatches us on a worker thread with no SynchronizationContext.
            //
            // Why low risk: this is test code. The worst case for a wrong call here
            // is a hung test, not a production incident.
            // See https://blog.stephencleary.com/2012/07/dont-block-on-async-code.html
            var exitCode = SilentProcessRunner.ExecuteCommandAsync(
                helmExePath,
                uninstallArgs,
                temporaryDirectory.DirectoryPath,
                logger.Debug,
                logger.Information,
                logger.Error,
                cancel: CancellationToken.None).GetAwaiter().GetResult();

            if (exitCode != 0)
            {
                logger.Error("Failed to uninstall Kubernetes Agent {AgentName} via Helm", AgentName);
            }
        }
    }
}
