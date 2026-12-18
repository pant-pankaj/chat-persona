#!/usr/bin/env bash
# Keeps trying to create the free Arm (Ampere A1) server until Oracle has capacity.
#
# Run it in Oracle Cloud Shell (the >_ icon at the top of the Oracle console):
#   bash oci-retry-create.sh
#
# Optional settings (put them before the command):
#   OCPUS=2 MEM=12 bash oci-retry-create.sh     smaller machine (default 4 OCPU / 24 GB)
#   WAIT=300 bash oci-retry-create.sh           seconds between tries (default 120)
#   SSH_KEY_FILE=~/mykey.pub bash ...           your own public key (default: ~/.ssh/id_rsa.pub, made if missing)
#
# Run it as a file (bash oci-retry-create.sh). Pasting it line by line into the terminal will not work.
#   SUBNET_OCID=ocid1.subnet... bash ...        a specific subnet (default: first public subnet found)
#
# Before running: create a network once with
#   Networking > Virtual cloud networks > Start VCN Wizard > "Create VCN with Internet Connectivity".
#
# Stays inside the Always Free limits: A1 shape, up to 4 OCPU / 24 GB, 100 GB boot volume.
set -uo pipefail

OCPUS="${OCPUS:-4}"
MEM="${MEM:-24}"
WAIT="${WAIT:-120}"
NAME="${NAME:-chat-persona}"
BOOT_GB="${BOOT_GB:-100}"
SHAPE="VM.Standard.A1.Flex"
COMP="${COMPARTMENT_OCID:-${OCI_TENANCY:-}}"

say() { echo "[$(date '+%H:%M:%S')] $*"; }

if ! command -v oci >/dev/null; then
  echo "The oci command is missing. Run this in Oracle Cloud Shell, where it is already installed."; exit 1
fi
if [[ -z "$COMP" ]]; then
  echo "Set COMPARTMENT_OCID to your tenancy OCID (Profile menu > Tenancy > OCID)."; exit 1
fi

# Don't create a second machine if one with this name is already there.
existing=$(oci compute instance list --compartment-id "$COMP" --display-name "$NAME" \
  --query 'data[?"lifecycle-state"!=`TERMINATED`] | [0].id' --raw-output 2>/dev/null)
if [[ -n "$existing" && "$existing" != "null" ]]; then
  say "A machine named '$NAME' already exists: $existing"
  oci compute instance list-vnics --instance-id "$existing" --query 'data[0]."public-ip"' --raw-output
  exit 0
fi

AD=$(oci iam availability-domain list --compartment-id "$COMP" --query 'data[0].name' --raw-output)
IMAGE=$(oci compute image list --compartment-id "$COMP" --operating-system "Canonical Ubuntu" \
  --operating-system-version "24.04" --shape "$SHAPE" --sort-by TIMECREATED --sort-order DESC \
  --query 'data[0].id' --raw-output)
SUBNET="${SUBNET_OCID:-$(oci network subnet list --compartment-id "$COMP" --all \
  --query 'data[?"prohibit-public-ip-on-vnic"==`false`] | [0].id' --raw-output)}"

if [[ -z "$SUBNET" || "$SUBNET" == "null" ]]; then
  echo "No public subnet found. Create one first:"
  echo "  Networking > Virtual cloud networks > Start VCN Wizard > Create VCN with Internet Connectivity"
  exit 1
fi
if [[ -z "$IMAGE" || "$IMAGE" == "null" ]]; then
  echo "Could not find the Ubuntu 24.04 Arm image in this region."; exit 1
fi

# RSA, because Cloud Shell runs in FIPS mode, which refuses ed25519 keys.
KEY="${SSH_KEY_FILE:-$HOME/.ssh/id_rsa.pub}"
if [[ ! -f "$KEY" ]]; then
  say "No SSH key found; creating one in Cloud Shell (${KEY%.pub})."
  mkdir -p "$HOME/.ssh" && ssh-keygen -t rsa -b 4096 -N "" -f "${KEY%.pub}" -q
fi
if [[ ! -f "$KEY" ]]; then
  echo "Could not create an SSH key. Make one with: ssh-keygen -t rsa -b 4096 -f ~/.ssh/id_rsa"; exit 1
fi

say "Region AD:  $AD"
say "Machine:    $SHAPE, $OCPUS OCPU, $MEM GB, Ubuntu 24.04, ${BOOT_GB} GB disk"
say "Retrying every ${WAIT}s until Oracle has capacity. Leave this tab open. Ctrl+C to stop."

try=0
while true; do
  try=$((try + 1))
  result=$(oci compute instance launch \
    --compartment-id "$COMP" \
    --availability-domain "$AD" \
    --shape "$SHAPE" \
    --shape-config "{\"ocpus\": $OCPUS, \"memoryInGBs\": $MEM}" \
    --image-id "$IMAGE" \
    --subnet-id "$SUBNET" \
    --assign-public-ip true \
    --boot-volume-size-in-gbs "$BOOT_GB" \
    --display-name "$NAME" \
    --ssh-authorized-keys-file "$KEY" \
    --query 'data.id' --raw-output 2>&1)

  if [[ "$result" == ocid1.instance.* ]]; then
    say "Got one on try $try. Waiting for it to start..."
    oci compute instance get --instance-id "$result" --wait-for-state RUNNING >/dev/null 2>&1
    ip=$(oci compute instance list-vnics --instance-id "$result" --query 'data[0]."public-ip"' --raw-output)
    say "Server is running."
    echo
    echo "  Public IP:  $ip"
    echo "  Log in:     ssh ubuntu@$ip"
    echo
    exit 0
  elif grep -qiE "out of (host )?capacity" <<<"$result"; then
    say "Try $try: no capacity yet. Next try in ${WAIT}s."
    sleep "$WAIT"
  elif grep -qiE "TooManyRequests|429" <<<"$result"; then
    say "Try $try: Oracle asked us to slow down. Waiting $((WAIT * 3))s."
    sleep $((WAIT * 3))
  elif grep -qiE "LimitExceeded|limit" <<<"$result"; then
    say "Oracle says this would go over your free limits. Use smaller OCPUS/MEM, or delete an existing A1 machine."
    echo "$result"; exit 1
  else
    say "Unexpected error (not a capacity problem):"
    echo "$result"; exit 1
  fi
done
