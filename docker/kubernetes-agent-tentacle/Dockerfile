FROM --platform=$BUILDPLATFORM golang:1.27@sha256:69a66737734b5ce5a8fd0d5f4a6f2cfa052d4c5771d9617947b0603680551deb AS bootstraprunnerbuilder

ARG TARGETARCH
ARG TARGETOS

ARG architectures="amd64 arm64 386 arm"

COPY docker/kubernetes-agent-tentacle/bootstrapRunner/* /bootstrapRunner/
WORKDIR /bootstrapRunner

# Create bin directory for multiple architectures
RUN mkdir -p bin

RUN for arch in $architectures; do \
        GOOS=linux GOARCH=$arch go build -ldflags "-s -w" -o "bin/bootstrapRunner-linux-$arch"; \
    done

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble@sha256:ab9c4d291fcbc3f644254386d417e41e7a49f84f0c8ea44df75fce346709245b

ARG BUILD_NUMBER
ARG BUILD_DATE
ARG TARGETARCH
ARG TARGETOS
ARG TARGETVARIANT

RUN groupadd -g 999 octopus \
    && useradd -m -u 999 -g octopus octopus \
    && mkdir -p -m 0700 /run/user/999 \
    && chown octopus:octopus /run/user/999 \
    && echo 'octopus:265536:65536' >> /etc/subuid \
    && echo 'octopus:265536:65536' >> /etc/subgid

EXPOSE 10933

COPY --chmod=755 docker/kubernetes-agent-tentacle/scripts/* /scripts/
COPY --from=bootstraprunnerbuilder bootstrapRunner/bin/* /bootstrapRunner/

# Copy the architecture detection script from source and make it executable
COPY --chmod=755 docker/kubernetes-agent-tentacle/bootstrapRunner/execute-bootstrapRunner.sh /bootstrapRunner/

# Install Tentacle
RUN --mount=type=bind,source=_artifacts/docker/tentacle_${BUILD_NUMBER}_${TARGETOS}-${TARGETARCH}${TARGETVARIANT}.deb,target=/tmp/tentacle.deb \
    groupadd ... && useradd ... \
    && apt-get update \
    && apt-get install -y --no-install-recommends /tmp/tentacle.deb curl \
    # Symlink the Tentacle executable without the capital T
    && ln -s /opt/octopus/tentacle/Tentacle /usr/bin/tentacle \
    # Make the /.dotnet directory so that we can ensure ownership for the
    # certificate store 
    && mkdir /.dotnet \
    # By default, OpenShift uses random UIDs 
    # This introduces support for it as per
    # https://docs.openshift.com/container-platform/4.15/openshift_images/create-images.html#use-uid_create-images
    && chgrp -R 0 /opt/octopus /.dotnet && chmod -R g=u /opt/octopus /.dotnet \
    # The same as above, but we shouldn't recursively own /etc, as it would add
    # ownership to system files like /etc/passwd
    # We own /etc/ssl/certs so we can do a rehash
    && chgrp 0 /etc /etc/ssl/certs && chmod g=u /etc /etc/ssl/certs \
    && rm -rf /var/lib/apt/lists/* /var/cache/apt/archives/* /tmp/*

ENV BOOTSTRAPRUNNEREXECUTABLEDIRECTORY=/bootstrapRunner/
ENV OCTOPUS_RUNNING_IN_CONTAINER=Y
ENV ACCEPT_EULA=N
ENV CustomPublicHostName=""
ENV ListeningPort=""
ENV MachinePolicy="Default Machine Policy"
ENV PublicHostNameConfiguration="ComputerName"
ENV BearerToken=""
ENV ServerApiKey=""
ENV ServerPassword=""
ENV ServerUsername=""
ENV ServerCommsAddress=""
ENV ServerPort=""
ENV ServerUrl=""
ENV ServerSubscriptionId=""
ENV Space="Default"
ENV DeploymentTargetEnabled="False"
ENV WorkerEnabled="False"
ENV TargetEnvironment=""
ENV AgentName=""
ENV TargetRole=""
ENV TargetTenant=""
ENV TargetTenantTag=""
ENV TargetTenantedDeploymentParticipation=""
ENV OCTOPUS__K8STENTACLE__NAMESPACE=""
ENV OCTOPUS__K8STENTACLE__EXECUTEINLOCALSHELL="False"
ENV OCTOPUS__K8STENTACLE__PODSERVICEACCOUNTNAME=""
ENV OCTOPUS__K8STENTACLE__PODVOLUMEJSON=""
ENV OCTOPUS__K8STENTACLE__DISABLEAUTOPODCLEANUP="False"
ENV TentacleHome=""
ENV TentacleApplications=""
ENV TentacleCertificateBase64=""
ENV TentaclePollingProxyHost=""
ENV TentaclePollingProxyPort=""
ENV TentaclePollingProxyUsername=""
ENV TentaclePollingProxyPassword=""

ENTRYPOINT ["/scripts/configure-and-run.sh"]

LABEL \
    org.label-schema.schema-version="1.0" \
    org.label-schema.name="Octopus Deploy Kubernetes Agent Tentacle" \
    org.label-schema.vendor="Octopus Deploy" \
    org.label-schema.url="https://octopus.com" \
    org.label-schema.vcs-url="https://github.com/OctopusDeploy/OctopusTentacle" \
    org.label-schema.license="Apache"  \
    org.label-schema.description="Octopus Kubernetes Agent Tentacle instance with auto-registration to Octopus Server" \
    org.label-schema.version=${BUILD_NUMBER} \
    org.label-schema.build-date=${BUILD_DATE}
