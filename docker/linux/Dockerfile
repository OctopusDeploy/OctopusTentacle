FROM ubuntu:24.04
ENV ASPNETCORE_URLS=http://+:80 DOTNET_RUNNING_IN_CONTAINER=true

# Apply Ubuntu security updates published since Canonical last refreshed the ubuntu:24.04 tag.
# Packages installed below are already the latest, but the ones shipped in the base image are not.
RUN apt-get update && \
    DEBIAN_FRONTEND=noninteractive apt-get upgrade -y && \
    apt-get clean && \
    rm -rf /var/lib/apt/lists/*

# .NET runtime dependencies.
RUN apt-get update && \
    apt-get install -y --no-install-recommends \
        ca-certificates \
        libicu74 \
        libssl3t64 && \
    apt-get clean && \
    rm -rf /var/lib/apt/lists/*

ARG BUILD_NUMBER
ARG BUILD_DATE

# The CLI tools this image is expected to provide; curl, jq, lsb-release, sudo, xxd and openssl are expected in the published surface.
# Customer deployment steps and Kubernetes lifecycle hooks shell out to them, so don't drop one just because nothing in this repo calls it.
# We use --no-install-recommends to avoid unexpectedly taking on new implied dependencies.
# See: https://github.com/OctopusDeploy/OctopusTentacle/pull/1312.
RUN apt-get update && \
    apt-get install -y --no-install-recommends \
        curl \
        dos2unix \
        jq \
        lsb-release \
        sudo \
        xxd \
        openssl && \
    apt-get clean && \
    rm -rf /var/lib/apt/lists/*

EXPOSE 10933

WORKDIR /tmp

COPY docker/linux/install-scripts/* /install-scripts/
RUN chmod +x /install-scripts/*.sh

COPY docker/linux/scripts/* /scripts/
RUN chmod +x /scripts/*.sh

# Install Docker daemon and CLI
COPY docker/linux/scripts/dockerd-entrypoint.sh /usr/local/bin/
RUN /install-scripts/install-docker.sh

# Install Tentacle
# BuildKit sets TARGETARCH (amd64 or arm64) for each platform being built.
# PackDebianPackage copies each architecture's package to _artifacts/docker/ under this name.
ARG TARGETARCH
COPY _artifacts/docker/tentacle_${BUILD_NUMBER}_linux-${TARGETARCH}.deb /tmp/tentacle.deb
RUN apt-get update && \
    apt-get install -y --no-install-recommends ./tentacle.deb && \
    apt-get clean && \
    rm -rf /var/lib/apt/lists/* && \
    ln -s /opt/octopus/tentacle/Tentacle /usr/bin/tentacle

# dbus and systemd, pulled in by install-docker.sh, generate a machine-id at build time that every container from this
# image would share. Both copies must be emptied, as each tool restores the other's.
RUN truncate -s 0 /etc/machine-id && rm -f /var/lib/dbus/machine-id

WORKDIR /

# We know this won't reduce the image size at all. It's just to make the filesystem a little tidier.
RUN rm -rf /tmp/*

ENV OCTOPUS_RUNNING_IN_CONTAINER=Y
ENV ACCEPT_EULA=N
ENV AsKubernetesTentacle=""
ENV BearerToken=""
ENV CustomPublicHostName=""
ENV DISABLE_DIND=N
ENV ListeningPort=""
ENV MachinePolicy="Default Machine Policy"
ENV PollingConnectionCount=""
ENV PublicHostNameConfiguration="ComputerName"
ENV ProxyName=""
ENV ServerApiKey=""
ENV ServerPassword=""
ENV ServerCommsAddress=""
ENV ServerPort=""
ENV ServerThumbprint=""
ENV ServerUrl=""
ENV ServerUsername=""
ENV Space="Default"
ENV TargetEnvironment=""
ENV TargetName=""
ENV TargetRole=""
ENV TargetTenant=""
ENV TargetTenantTag=""
ENV TargetTenantedDeploymentParticipation=""
ENV TargetWorkerPool=""
ENV TentacleCertificateBase64=""

VOLUME /var/lib/docker

ENTRYPOINT [ "/scripts/configure-and-run.sh" ]

LABEL \
    org.label-schema.schema-version="1.0" \
    org.label-schema.name="Octopus Deploy Tentacle" \
    org.label-schema.vendor="Octopus Deploy" \
    org.label-schema.url="https://octopus.com" \
    org.label-schema.vcs-url="https://github.com/OctopusDeploy/OctopusTentacle" \
    org.label-schema.license="Apache"  \
    org.label-schema.description="Octopus Tentacle instance with auto-registration to Octopus Server" \
    org.label-schema.version=${BUILD_NUMBER} \
    org.label-schema.build-date=${BUILD_DATE}
