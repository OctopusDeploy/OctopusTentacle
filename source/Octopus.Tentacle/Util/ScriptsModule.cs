using System.IO;
using Autofac;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Configuration.Instances;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Locking;
using Octopus.Tentacle.Scripts;

namespace Octopus.Tentacle.Util
{
    public class ScriptsModule : Module
    {
        protected override void Load(ContainerBuilder builder)
        {
            base.Load(builder);

            if (KubernetesSupportDetection.IsRunningAsKubernetesAgent)
            {
                // Each agent runs in its own pod, so there are no other instances on the host to drain
                builder.RegisterType<NoHostUpgradeLock>().As<IHostUpgradeLock>().SingleInstance();
            }
            else
            {
                // Created at startup, so it knows which upgrades happened before this process started
                builder.Register(c =>
                    {
                        var instanceSelector = c.Resolve<IApplicationInstanceSelector>();
                        var directory = Path.Combine(ApplicationInstanceStore.GetMachineConfigurationHomeDirectory(), instanceSelector.ApplicationName.ToString(), HostUpgradeLock.DirectoryName);
                        return new HostUpgradeLock(directory, () => instanceSelector.Current.InstanceName ?? "Tentacle", c.Resolve<ISystemLog>());
                    })
                    .As<IHostUpgradeLock>()
                    .SingleInstance()
                    .AutoActivate();
            }

            builder.RegisterType<TentacleUpgradeGate>().SingleInstance();
            builder.RegisterType<ScriptIsolationMutex>().SingleInstance();
        }
    }
}
