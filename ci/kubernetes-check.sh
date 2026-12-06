#!/bin/sh
# Renders the Kubernetes example (deploy/kubernetes/overlays/example) with its committed
# *.example files, with and without the TURN/TLS component, and validates the result and the
# cluster-side settings against the Kubernetes, Traefik and k3s schemas. Also checks that the
# overlay's image tag reaches the app, that both network policies name the ingress controller's
# namespace (no placeholder left), and that LiveKit's advertised media ports equal the hostPort
# numbers. Needs kubectl and kubeconform (the alpine/k8s image has both) and network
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

# The cluster-side example (k3s Traefik settings) is applied on its own by the cluster admin.
if kubeconform -strict -summary -schema-location default -schema-location "$crds" "$root/deploy/kubernetes/cluster/"*.yaml; then
  echo "ok    cluster settings"
else
  echo "FAIL  cluster settings"
  failed=1
fi

# The overlay's `images:` entry must reach the Deployment (upgrades and rollbacks are made there).
sed -e 's|^    newTag: .*|    newTag: 9.9.9-check|' "$overlay/kustomization.yaml" > "$work/k.yaml" && mv "$work/k.yaml" "$overlay/kustomization.yaml"
if kubectl kustomize "$overlay" | grep -q 'image: registry.digixoil.se/meety:9.9.9-check$'; then
  echo "ok    the overlay's image tag reaches the app Deployment"
else
  echo "FAIL  the overlay's image tag does not reach the app Deployment"
  failed=1
fi

# Both network policies must name the ingress controller's namespace; a placeholder left in
# would shut the app (and LiveKit signaling) off from the ingress.
if grep -q 'INGRESS_NAMESPACE' "$work/example.yaml"; then
  echo "FAIL  a network policy still names INGRESS_NAMESPACE (set it in the overlay's patches)"
  failed=1
elif [ "$(grep -c 'kubernetes.io/metadata.name: kube-system' "$work/example.yaml")" -ge 2 ]; then
  echo "ok    the app and LiveKit network policies admit the ingress namespace"
else
  echo "FAIL  the app or LiveKit network policy does not admit the ingress namespace"
  failed=1
fi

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

# TURN must stay scoped to LiveKit (an unscoped embedded TURN relays to any public address).
if grep -q '^  deny_peer_cidrs: ' "$overlay/livekit.yaml.example"; then
  echo "ok    TURN peer scope present in livekit.yaml.example"
else
  echo "FAIL  livekit.yaml.example has no turn.deny_peer_cidrs"
  failed=1
fi

exit "$failed"
