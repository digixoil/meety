#!/bin/sh
# Renders the Kubernetes example (deploy/kubernetes/overlays/example) with its committed
# *.example files, with and without the TURN/TLS component, and validates the result against the
# Kubernetes and Traefik schemas. Also checks that LiveKit's advertised media ports equal the
# hostPort numbers. Needs kubectl and kubeconform (the alpine/k8s image has both) and network
# access for the schemas. Never contacts a cluster.
#
# POSIX sh. Usage: sh ci/kubernetes-check.sh
set -eu

root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
kube_version="${MEETY_KUBE_VERSION:-1.33.0}"
crds='https://raw.githubusercontent.com/datreeio/CRDs-catalog/main/{{.Group}}/{{.ResourceKind}}_{{.ResourceAPIVersion}}.json'

cp -R "$root/deploy/kubernetes" "$work/"
overlay="$work/kubernetes/overlays/example"
cp "$overlay/secrets.properties.example" "$overlay/secrets.properties"
cp "$overlay/livekit.yaml.example" "$overlay/livekit.yaml"

failed=0
check() {
  name="$1"
  if kubectl kustomize "$overlay" > "$work/$name.yaml" \
    && kubeconform -strict -summary -kubernetes-version "$kube_version" \
         -schema-location default -schema-location "$crds" "$work/$name.yaml"; then
    printf 'ok    %s\n' "$name"
  else
    printf 'FAIL  %s\n' "$name"
    failed=1
  fi
}

check example
sed -e 's|^# components:|components:|' -e 's|^#   - ../../components/traefik-turn-tls|  - ../../components/traefik-turn-tls|' \
  "$overlay/kustomization.yaml" > "$work/k.yaml" && mv "$work/k.yaml" "$overlay/kustomization.yaml"
grep -q '^components:' "$overlay/kustomization.yaml" || { echo "FAIL  could not enable the TURN component"; exit 1; }
check example-with-turn-tls

# LiveKit advertises the ports from its configuration; the node must publish exactly those.
for key in tcp_port udp_port; do
  port="$(awk -v k="$key:" '$1=="rtc:"{r=1} r && $1==k {print $2; exit}' "$overlay/livekit.yaml.example")"
  if grep -q "hostPort: $port\$" "$root/deploy/kubernetes/base/livekit.yaml"; then
    printf 'ok    rtc.%s %s published as hostPort\n' "$key" "$port"
  else
    printf 'FAIL  rtc.%s %s is not a hostPort in base/livekit.yaml\n' "$key" "$port"
    failed=1
  fi
done

exit "$failed"
