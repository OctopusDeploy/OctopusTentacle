using Autofac;
using Octopus.Tentacle.Background;
using Octopus.Tentacle.Core.Services.Scripts.Locking;
using Octopus.Tentacle.Scripts;
using Octopus.Tentacle.Upgrade;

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
                builder.Register(_ => new TentacleUpgradeGate()).SingleInstance();
            }
            else
            {
                builder.RegisterType<HostUpgradeDrainState>().AsSelf().As<IHostUpgradeDrain>().SingleInstance();
                builder.Register(c => new TentacleUpgradeGate(c.Resolve<IHostUpgradeDrain>())).SingleInstance();
                builder.RegisterType<TentacleInstancesOnHost>().As<ITentacleInstancesOnHost>().SingleInstance();
                builder.RegisterType<HostUpgradeDrainTask>().As<IBackgroundTask>().SingleInstance();
            }

            builder.RegisterType<ScriptIsolationMutex>().SingleInstance();
        }
    }
}
