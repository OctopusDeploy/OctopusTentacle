using Autofac;
using Octopus.Tentacle.Kubernetes.Crypto;

namespace Octopus.Tentacle.Kubernetes.Configuration
{
    public class KubernetesConfigurationModule : Module
    {
        protected override void Load(ContainerBuilder builder)
        {      
            builder.RegisterType<ConfigMapKeyValueStore>().SingleInstance();
            builder.RegisterType<KubernetesMachineEncryptionKeyProvider>().As<IKubernetesMachineEncryptionKeyProvider>().SingleInstance();
            builder.RegisterType<KubernetesMachineKeyEncryptor>().As<IKubernetesMachineKeyEncryptor>().SingleInstance();
        }
    }
}