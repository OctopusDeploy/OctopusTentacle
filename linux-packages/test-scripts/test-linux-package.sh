#!/bin/bash
set -eux

# Test that the tentacle*.deb or tentacle*.rpm package installs a Tentacle command that runs successfully.

PACKAGE_FILENAME="$1"
SCRIPT_DIR=$(dirname "${BASH_SOURCE[0]}")

stat "$PACKAGE_FILENAME"
. $SCRIPT_DIR/install-package.sh "$PACKAGE_FILENAME"

# Confirm that Tentacle is on the path
# We don't use `which Tentacle` here as, although Tentacle should have been installed, we can't trust that `which` exists.
Tentacle --version
echo "Tentacle binary lives in the path."
echo ""

# Confirm that the version reported by Tentacle is the expected one.
#
# Neither side can be compared raw, because the two are stamped from different
# OctoVersion fields:
#
#   a. Tentacle prints its AssemblyInformationalVersion (see VersionCommand.cs),
#      which build/Build.cs stamps from OctoVersionInfo.InformationalVersion,
#      i.e. '<FullSemVer>+Branch.<branch>.Sha.<sha>'. BUILD_NUMBER is the bare
#      FullSemVer, so the '+...' build metadata has to come off the reported
#      version before the two can match. This applies to CI builds too, not
#      just local ones.
#
#   b. A local NUKE build additionally appends '-<yyyyMMddHHmmss>' to FullSemVer
#      (build/Build.cs), and that timestamp is never stamped into the binary. On
#      TeamCity there is no such suffix and stripping it is a no-op, so this
#      makes the target runnable locally without weakening what CI asserts.
#
# testing/docker-linux/build-and-test-linux-docker-image.sh normalises the same
# two things for the same reasons - keep the two in step.
#
# The timestamp is stripped with a bash regex rather than sed, for the same
# reason `which` is avoided above: this runs on distributions as old as Ubuntu
# 16.04, and the fewer tools it assumes, the better.
TENTACLE_VERSION=$(Tentacle --version)
echo "Tentacle is reporting version $TENTACLE_VERSION."

REPORTED_VERSION="${TENTACLE_VERSION%%+*}"

if [[ "$BUILD_NUMBER" =~ ^(.*)-[0-9]{14}$ ]]; then
  EXPECTED_VERSION="${BASH_REMATCH[1]}"
else
  EXPECTED_VERSION="$BUILD_NUMBER"
fi

if [[ "$REPORTED_VERSION" != "$EXPECTED_VERSION" ]]; then
  echo "Tentacle version was $REPORTED_VERSION but expected version was $EXPECTED_VERSION."
  exit 1
fi
echo "The installed Tentacle version matches the expected one."
echo ""

# Creating, protecting and re-owning the configuration encryption key calls libc and OpenSSL directly,
# so it is exercised here on every distribution we package for.
INSTANCE_NAME="package-test"
CONFIGURATION_FILE="/etc/octopus/$INSTANCE_NAME/tentacle.config"
MACHINE_KEY_FILE="/var/lib/octopus/tentacle/$INSTANCE_NAME/keys/config-encryption.key"

mkdir -p "$(dirname "$CONFIGURATION_FILE")"
Tentacle create-instance --instance "$INSTANCE_NAME" --config "$CONFIGURATION_FILE"
Tentacle new-certificate --instance "$INSTANCE_NAME"

if ! grep -qF 'key="Tentacle.Certificate">AESGCM-V1$' "$CONFIGURATION_FILE"; then
  echo "The Tentacle certificate in $CONFIGURATION_FILE was not encrypted with the versioned machine key scheme."
  exit 1
fi
echo "The Tentacle certificate is encrypted with the key generated for this machine."

MACHINE_KEY_MODE=$(stat -c %a "$MACHINE_KEY_FILE")
if [[ "$MACHINE_KEY_MODE" != "600" ]]; then
  echo "$MACHINE_KEY_FILE has permissions $MACHINE_KEY_MODE but only its owner should be able to read or write it (600)."
  exit 1
fi
echo "The machine key file can only be read by its owner."

# A numeric uid stands in for the service user, as minimal images may not have useradd.
SERVICE_USER_ID=4321
chown "$SERVICE_USER_ID" "$CONFIGURATION_FILE"
Tentacle upgrade-configuration-encryption --instance "$INSTANCE_NAME"

for KEY_PATH in "$MACHINE_KEY_FILE" "$(dirname "$MACHINE_KEY_FILE")"; do
  KEY_PATH_OWNER=$(stat -c %u "$KEY_PATH")
  if [[ "$KEY_PATH_OWNER" != "$SERVICE_USER_ID" ]]; then
    echo "$KEY_PATH is owned by uid $KEY_PATH_OWNER but the configuration is owned by uid $SERVICE_USER_ID, so the service could not read its key."
    exit 1
  fi
done
echo "The machine key was given to the owner of the configuration."
echo ""

# Answer the polling Tentacle prompts with defaults. The stub sudo fails the first configuration command, so nothing is configured,
# and the stub hostname stands in for the real one, which minimal images such as amazonlinux don't have.
# Skipped on images without xargs (amazonlinux), which the script needs to read environments and roles.
if ! command -v xargs > /dev/null; then
  echo "Skipping the configure-tentacle.sh check: this image has no xargs."
else
  STUB_DIR=$(mktemp -d)
  printf '#!/bin/sh\nexit 1\n' > "$STUB_DIR/sudo"
  printf '#!/bin/sh\necho package-test-host\n' > "$STUB_DIR/hostname"
  chmod +x "$STUB_DIR/sudo" "$STUB_DIR/hostname"
  CONFIGURE_ANSWERS=$'configure-script-test\n2\n\n\nhttp://localhost:1\n\nAPI-TEST\n\n\n\n\n\nTest\ntest\n\n'
  CONFIGURE_OUTPUT=$(PATH="$STUB_DIR:$PATH" timeout 60 bash /opt/octopus/tentacle/configure-tentacle.sh <<< "$CONFIGURE_ANSWERS" 2>&1 || true)

  if [[ "$CONFIGURE_OUTPUT" == *"configure-tentacle.sh: line "* ]]; then
    echo "configure-tentacle.sh hit a bash error while prompting for a polling Tentacle:"
    echo "$CONFIGURE_OUTPUT"
    exit 1
  fi
  if [[ "$CONFIGURE_OUTPUT" != *'--server-comms-port "10943"'* ]]; then
    echo "configure-tentacle.sh did not default a polling Tentacle to comms port 10943:"
    echo "$CONFIGURE_OUTPUT"
    exit 1
  fi
  echo "configure-tentacle.sh prompts for a polling Tentacle without bash errors."
fi
echo ""

echo "All tests passed."
echo ""
