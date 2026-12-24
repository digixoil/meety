# Kubernetes example

A generic Kustomize example that deploys the Meety application together with
its LiveKit media server into one namespace. It suits a single-node cluster
such as k3s on a home server, and a small cluster with one node dedicated to
media. Docker Compose (`../compose/`) remains a supported way to deploy Meety.

```text
deploy/kubernetes/
  base/                       app, LiveKit, ingress, network policies (no instance values)
  overlays/example/           one instance: copy this folder and edit it
    kustomization.yaml        image tag, ingress class, TLS issuer, ingress controller namespace
    config.properties         public URLs (ingress hosts are taken from them), proxy network, limits
    secrets.properties.example  LiveKit API key and secret; optional creation code, signing secret, API keys
    livekit.yaml.example      LiveKit configuration (stored as a Secret)
  components/traefik-turn-tls/  optional TURN over TLS on 443 through Traefik
  cluster/k3s-traefik-config.yaml  cluster-side Traefik settings for k3s (applied by the cluster admin)
  verify.sh                   checks a deployment from outside, by its public names
```

## Contents

- [How it fits together](#how-it-fits-together)
- [Cluster requirements](#cluster-requirements)
- [Scenarios](#scenarios)
- [Client addresses](#client-addresses)
- [Install](#install)
- [Check the deployment](#check-the-deployment)
- [Upgrade, roll back, remove](#upgrade-roll-back-remove)
- [Limits of this example](#limits-of-this-example)

## How it fits together

| Name | Goes to | Through |
|---|---|---|
| `https://meet.<domain>` | Service `meety` :8080 (app and API) | Ingress |
| `wss://rtc.<domain>/rtc` | Service `livekit` :7880 (signaling) | Ingress; only `/rtc` is routed, so the LiveKit management API (`/twirp`) is not exposed |
| node TCP 7881, UDP 7882 | LiveKit media (WebRTC over TCP and UDP) | `hostPort` on the media node: browsers connect directly |
| node UDP 3478, `turn.<domain>:443` | LiveKit TURN relay (when enabled) | `hostPort`; TLS through the Traefik component |

- **App:** a Deployment with 1 replica and the Recreate strategy. It runs as a
  non-root user with a read-only root filesystem and no service account token.
  - The key ring that protects the display-name cookie lives on a small
    ReadWriteOnce PVC, so saved names survive restarts and upgrades.
  - Rate limits are kept in memory, which is why there is a single replica.
- **LiveKit:** a Deployment with 1 replica and the Recreate strategy, pinned
  by `nodeSelector` to the node labelled `meety.media=true`.
  - LiveKit tells browsers the node's address and the media port numbers. The
    `hostPort` values must therefore equal `rtc.tcp_port` and `rtc.udp_port`
    in `livekit.yaml`; `ci/kubernetes-check.sh` checks this.
  - A LiveKit restart ends the active meetings.
  - Multi-node LiveKit needs Redis and is out of scope.
- **Probes:** readiness uses `/health/live`. While LiveKit is down the app
  stays in the Service and answers "Media server unavailable" itself; with
  readiness on `/health/ready`, visitors would get a bare 503 from the ingress
  instead. Use `/health/ready` (which checks that LiveKit's room API answers and accepts the key and secret) for
  monitoring.
- **Network policies:**
  - LiveKit signaling and its management API accept connections only from the
    app and the ingress controller's namespace. Its media ports are open.
  - The app's port 8080 accepts connections only from the ingress
    controller's namespace. The pod network is a trusted proxy network
    (`Meety__Proxy__TrustedNetworks__0`), so any other pod could claim a
    client address and dodge the per-address limits. The kubelet's probes
    come from the node, which network plugins usually admit (k3s does);
    if the app restarts with failing probes, admit the node addresses. Set the
    controller's namespace in both patches of the overlay; a controller on
    the host network arrives with node addresses and needs an `ipBlock`
    instead. Check it after installing ([Install](#install)). The rule, as
    rendered:

    ```yaml
    spec:
      podSelector: {matchLabels: {app.kubernetes.io/name: meety}}
      policyTypes: [Ingress]
      ingress:
        - from:
            - namespaceSelector:
                matchLabels:
                  kubernetes.io/metadata.name: kube-system   # your controller's namespace
          ports:
            - port: 8080
    ```
  - The policies take effect only if the network plugin enforces them (k3s
    does by default).
- **Pod Security:** the namespace enforces `privileged`, because the
  `baseline` and `restricted` profiles forbid `hostPort`. It warns and audits
  against `restricted`, so any other gap is reported. Everything apart from
  LiveKit's host ports meets the `restricted` profile.

## Cluster requirements

What the cluster must provide. Its administrator sets these up once; the
overlay does not change shared cluster components.

| # | Requirement | Why | Check |
|---|---|---|---|
| 1 | Kubernetes 1.29 or later; a default StorageClass | the 16 MiB key ring volume | `kubectl get storageclass` shows a `(default)` |
| 2 | An ingress controller with WebSocket support (the example assumes Traefik, the k3s default) | signaling is a WebSocket on `rtc.<domain>/rtc` | `verify.sh`: "reaches LiveKit" |
| 3 | A network plugin with `hostPort` support (portmap; k3s, Calico and Cilium have it) | LiveKit's media ports are published on its node | `ss -lntu` on the node shows 7881/tcp, 7882/udp |
| 4 | Admission allows `hostPort` in the namespace: Pod Security `privileged` (set by `namespace.yaml`), and an exception in Kyverno or Gatekeeper if they run | baseline and restricted forbid `hostPort` | the LiveKit pod is created (`kubectl -n meety get pods`) |
| 5 | NetworkPolicy enforced by the network plugin (k3s: yes) | otherwise the policies are kept but have no effect | a pod in another namespace cannot reach `livekit.meety:7880` |
| 6 | **The visitor's address reaches the ingress controller** (Service `externalTrafficPolicy: Local` or an equivalent) and, behind an edge proxy, the controller **trusts that proxy's forwarded headers** ([Client addresses](#client-addresses)) | rate limits and the creation-code lockout count per visitor address; otherwise all visitors share one budget | starting meetings from two public addresses: one is limited, the other is not |
| 7 | A media node labelled `meety.media=true`; its TCP 7881, UDP 7882 (and UDP 3478 with TURN) free, open in its firewall and forwarded from the public address | browsers send media straight to LiveKit | real-device call (`doc/manual-testing.md`) |
| 8 | UDP buffers of the media node raised: `sysctl -w net.core.rmem_max=5000000 net.core.wmem_max=5000000` (persist in `/etc/sysctl.d/`) | LiveKit warns "UDP receive buffer is too small for a production set-up" (its warning names the size it expects); small buffers can drop packets in larger meetings | the warning is absent from `kubectl -n meety logs deploy/livekit` |
| 9 | TLS for `meet.<domain>` and `rtc.<domain>`: cert-manager with an issuer, or certificates at an edge proxy | browsers need HTTPS for camera and microphone | `verify.sh`: certificates |
| 10 | Optional TURN over TLS on 443 of `turn.<domain>`: a TCP route by SNI to LiveKit port 5349 (Traefik `IngressRouteTCP` component, or the edge proxy) | networks that allow only HTTPS | `verify.sh <meet> <rtc> <turn>`: STUN over TLS |
| 11 | DNS: the names resolve to the ingress (or edge) address; synchronized node clocks | join tokens are valid for minutes | `verify.sh`: DNS |
| 12 | Pull access to the image: releases are public on Docker Hub as `docker.io/russlank/meety` (the example's image), or use your copy (`newName` in the overlay's `images:`) | | the app pod starts; for a private registry add an image pull secret to the `meety` Deployment |

## Scenarios

| | A. Cluster faces the internet | B. Behind an edge proxy |
|---|---|---|
| Example | k3s on a server with ports 80/443 | a cluster behind an existing proxy (Docker Traefik, a CDN) that terminates TLS |
| Path of a page request | visitor → ingress controller → app | visitor → edge proxy → ingress controller → app |
| TLS | cert-manager (overlay annotation and `tls:` as in the example) | at the edge: remove the annotation and the `tls:` section (patch below) |
| Ingress controller setting | `externalTrafficPolicy: Local` | `externalTrafficPolicy: Local` and `forwardedHeaders.trustedIPs` = the edge's address |
| `Meety__Proxy__TrustedNetworks__N` | `__0` = the controller's pod network (k3s `10.42.0.0/16`) | `__0` = the controller's pod network, `__1` = the edge's address as the controller sees it (not needed when that is the pod gateway, see below) |
| TURN over TLS | component `traefik-turn-tls` | an SNI TCP route at the edge to a NodePort for LiveKit 5349 |

For k3s, [cluster/k3s-traefik-config.yaml](cluster/k3s-traefik-config.yaml)
holds the controller settings for both (the `trustedIPs` part only for B).

Overlay changes for B (in `kustomization.yaml`, replacing the Ingress patch):

```yaml
patches:
  - target: { kind: Ingress, name: meety }
    patch: |-
      - op: add
        path: /spec/ingressClassName
        value: traefik
      - op: remove
        path: /spec/tls
```

For TURN over TLS through the edge, expose LiveKit's TURN port on a node port
for the edge's TCP route (the edge terminates TLS, as `turn.external_tls`
expects):

```yaml
apiVersion: v1
kind: Service
metadata:
  name: livekit-turn-tls
spec:
  type: NodePort
  selector:
    app.kubernetes.io/name: livekit
  ports:
    - port: 5349
      targetPort: turn-tls
      nodePort: 30349
```

Then let the `livekit` network policy admit that traffic on port 5349: add an
`ipBlock` for the address it arrives from (through a NodePort usually a node
address, not the edge's) to the policy's first rule.

TURN in `livekit.yaml` is off in the example; enabled as written it is
standard TURN, with LiveKit's built-in rules, which let anyone in a meeting
relay to any public address. Hardened TURN (relays only to LiveKit) takes the
lines printed by `deploy/compose/set-turn-scope.sh --print <node address>`
(or `--print --discover`): `rtc.node_ip`, `rtc.use_external_ip: false` and
the TURN peer lists. Apply the Secret and recreate the LiveKit pod; when the
address changes, do it again. See
[security.md](../../doc/security.md#turn) and
[deployment.md](../../doc/deployment.md#turn-security).

## Client addresses

Meety counts its rate limits and failed creation codes per visitor address,
which it takes from `X-Forwarded-For`. It reads that header from the right,
one hop at a time, for as long as each hop is a trusted proxy
(`Meety__Proxy__TrustedNetworks__N`). The first untrusted address is the
visitor; anything a visitor writes into the header is to the left of it and
is ignored. Hence:

- **List every proxy between the visitors and the app**, and nothing else: the
  ingress controller's pod network, plus the edge proxy's address in
  scenario B. A visitor-facing range in the list would let visitors choose
  their address.
- **Every proxy must pass the visitor's address on.** The ingress controller
  must see the real source (`externalTrafficPolicy: Local`; with `Cluster`,
  kube-proxy replaces it with a node address). Behind an edge proxy, the
  controller must trust the edge's `X-Forwarded-For`: Traefik drops the header
  from untrusted senders. Never use Traefik's `forwardedHeaders.insecure`.
- **Symptom when it is wrong:** many visitors see "Try again in N seconds" at
  once, or one person's wrong creation codes block everyone from starting
  meetings for a quarter hour.

**An edge proxy in Docker on a cluster node** (for example a Docker Traefik in
front of k3s on the same host) usually does not arrive with its own address.
Docker masquerades traffic that leaves its bridge network, so the in-cluster
Traefik sees the pod gateway (k3s: `10.42.0.1`).

- Trust exactly that address in `forwardedHeaders.trustedIPs`
  (`10.42.0.1/32`).
- Meety needs no `TrustedNetworks__1` then, since the gateway lies inside
  the pod network in `__0`.
- **Condition:** every connection that reaches Traefik through that NAT is
  now trusted. Traefik's ports must therefore be reachable only through the
  edge, from the internet and from the LAN. Check from another machine that
  the node's Traefik ports (its LoadBalancer or NodePorts) do not answer, or
  that a forged `X-Forwarded-For` is dropped (the controller logs the real
  address).
- **Local processes and containers on the node** arrive the same way, with
  the gateway address, so "only through the edge" cannot cover them. They
  can choose the address Meety sees, and they share one rate-limit budget.
  That is acceptable when the host is yours; it is why a deployment check
  run on the host counts against one shared address. To check, send a
  forged `X-Forwarded-For` from the internet, the LAN and the node: only
  the node's own requests should keep it.

To see what arrives, run `traefik/whoami` behind the same ingress for a
moment. Its `X-Forwarded-For` should end with the visitor's address (scenario
A), or with the visitor's and then the edge's address (B). The last address
in it is what goes into `trustedIPs` and `TrustedNetworks__1`:

```sh
kubectl create namespace whoami
kubectl -n whoami create deployment whoami --image=traefik/whoami:v1.11
kubectl -n whoami expose deployment whoami --port 80
kubectl -n whoami create ingress whoami --rule="whoami.<domain>/*=whoami:80"   # plus a DNS name (and the edge route, in B)
curl -s https://whoami.<domain>/ | grep -E 'RemoteAddr|X-Forwarded-For'
kubectl delete namespace whoami
```

## Install

```sh
cp -r deploy/kubernetes/overlays/example my-meety     # keep it next to base/ or fix the ../../ paths
cd my-meety
docker run --rm livekit/livekit-server:v1.13.11 generate-keys
cp secrets.properties.example secrets.properties      # the key pair; optional code, signing secret, API keys
cp livekit.yaml.example livekit.yaml                  # the same key pair under keys:
$EDITOR config.properties kustomization.yaml          # host names, proxy network, ingress settings
kubectl kustomize . | less                            # review what will be applied
kubectl apply -k .
kubectl -n meety rollout status deploy/livekit
kubectl -n meety rollout status deploy/meety
```

Check the network policies: a pod in another namespace must time out
(curl prints `000`), the ingress controller must get `Healthy`:

```sh
kubectl run np-test -n default --rm -i --restart=Never --image=curlimages/curl:8.17.0 -- \
  curl -s -m 5 -o /dev/null -w '%{http_code}\n' http://meety.meety:8080/health/live
kubectl run np-test -n kube-system --rm -i --restart=Never --image=curlimages/curl:8.17.0 -- \
  curl -s -m 5 http://meety.meety:8080/health/live    # your controller's namespace
```

If the controller's namespace enforces Pod Security `restricted`, it refuses
the second pod; ask the controller itself instead (Traefik's image has
`wget`):

```sh
kubectl -n kube-system exec deploy/traefik -- wget -qO- -T 5 http://meety.meety:8080/health/live
```

The files `secrets.properties` and `livekit.yaml` are ignored by git; keep
them out of version control, or replace the generators with a secrets tool
(Sealed Secrets, External Secrets, SOPS). With such a tool the Secret keeps
its name when a value changes, so nothing restarts on its own: the app and
LiveKit read their settings only at start. After changing a secret or
LiveKit's configuration, restart what uses it
(`kubectl -n meety rollout restart deploy/livekit deploy/meety`; a LiveKit
restart ends the active meetings).

Settings to check:

| Setting | Where | Value |
|---|---|---|
| Public URLs | `config.properties` | `https://meet.<domain>` and `wss://rtc.<domain>`, without a port, path or trailing slash (the ingress host names are cut from them) |
| Trusted proxies | `config.properties` | every proxy hop: the ingress controller's pod network (k3s: `10.42.0.0/16`), plus the edge proxy in scenario B ([Client addresses](#client-addresses)) |
| Image | `kustomization.yaml` `images:` | the release tag; `newName` for another registry |
| Ingress class, TLS issuer | `kustomization.yaml` patches | your controller and cert-manager issuer (scenario B: no TLS in the cluster) |
| Ingress controller namespace | `kustomization.yaml`, both network policy patches | where its pods run (k3s: `kube-system`) |
| Public media address | `livekit.yaml` | `use_external_ip: true` finds it with STUN; on a LAN-only cluster set `node_ip`; hardened TURN sets `node_ip` and `use_external_ip: false` with the peer lists (see above) |
| Creation code | `secrets.properties` | at least 8 characters before the address is shared |
| Plan for later | `secrets.properties` | `Meety__Scheduling__SigningSecret` (`openssl rand -base64 32`); empty = off. Changing it invalidates every planned link sent so far |
| Integration API | `secrets.properties`, `config.properties` | `Meety__Integrations__0__Id` and `Meety__Integrations__0__Keys__0` (32–512 visible ASCII characters, no spaces); empty = off. Optional `Meety__Integrations__0__ReturnOrigins__0`, notifications (`Meety__Integrations__0__NotificationUrl`, `NotificationKeyId`; `NotificationSecret` in the secrets; needs LiveKit's webhooks), and `Meety__Integration__ReferencePage`, `MaxDurationMinutes`, `MaxConnections`, `MaxConnectionsPerParticipant` and `LaunchMinutes`. Consider limiting `/integration` at the ingress to the calling servers' addresses |
| Telemetry (optional) | `config.properties`; headers in `secrets.properties` | `OTEL_EXPORTER_OTLP_ENDPOINT` (for example `http://otel-collector.monitoring:4317`), optional `OTEL_EXPORTER_OTLP_PROTOCOL`, `OTEL_SERVICE_NAME`, `OTEL_EXPORTER_OTLP_HEADERS`; absent = off ([observability.md](../../doc/observability.md#turning-export-on-in-a-deployment)). The network policies restrict only incoming traffic |

Every variable is described in `doc/configuration.md`, and the LiveKit settings
mirror `LIVEKIT_CONFIG` in `../compose/compose.yaml`. An invalid value stops
the app at start (its log names the setting); with one replica that is an
outage until it is fixed. Changing a value in the generated ConfigMap or
Secrets changes their name hash, so `kubectl apply -k .` restarts exactly the
pods that use them (not so with a secrets tool, see above).

## Check the deployment

From any computer, by the public names (no cluster access needed):

```sh
MEETY_CREATION_CODE='<code, if set>' deploy/kubernetes/verify.sh meet.<domain> rtc.<domain> turn.<domain>
```

It prints `PASS`, `FAIL` or `WARN` per check, never secrets, and exits 0
without a `FAIL`. With a creation code, each run uses one of the 5 wrong-code
attempts per quarter hour of the address it runs from. After 5 runs within 15
minutes, starting from that address is locked for the rest of the quarter hour.
The script then reports the limit as a `WARN` and skips start and join. Run it
from a machine whose address nobody else needs for starting meetings. It checks DNS, certificates, readiness, version, HSTS and
CSP, signaling through the ingress, that `/twirp` is not reachable, an API flow
up to a join token LiveKit accepts, the cross-site refusal and (with a TURN
name) TURN over TLS. It works for Compose deployments too.

In the cluster:

```sh
kubectl -n meety get pods                                            # both Running, 1/1
kubectl -n meety logs deploy/livekit | grep -o '"nodeIP":"[^"]*"'    # the public address, not a private one
kubectl -n meety logs deploy/livekit | grep -c 'found external IP via STUN'   # hardened TURN: 0 (node_ip is used)
kubectl -n meety logs deploy/livekit | grep -c 'UDP receive buffer'  # 0 once the node's buffers are raised
```

Not visible from one computer: per-visitor rate limits (start meetings from
two public addresses, [Client addresses](#client-addresses)) and the media
ports (hold a call between a computer and a phone on mobile data, the
real-device checks in `doc/manual-testing.md`).

## Upgrade, roll back, remove

| Task | How |
|---|---|
| Upgrade the app | set the new `newTag` under `images:` (the Meety image's entry) (read the CHANGELOG upgrade notes), `kubectl apply -k .`, check as above. Meetings continue, since only the app restarts |
| Upgrade LiveKit | add an `images:` entry `name: livekit/livekit-server` with the new `newTag` and compare `livekit.yaml` with the newest example. LiveKit restarts and active meetings end |
| Roll back | set the previous `newTag` and `kubectl apply -k .` (keep the overlay in version control to have the history). `kubectl -n meety rollout undo deploy/meety` also works, but the next `apply` reverts it |
| Rotate the LiveKit keys | new pair in both `secrets.properties` and `livekit.yaml`, `kubectl apply -k .`; both pods restart and active meetings end |
| Remove | `kubectl delete -k .` deletes everything, including the key ring PVC (saved names reset) |

## Limits of this example

- One app replica and one LiveKit node. Several app replicas would need a
  shared key ring (ReadWriteMany volume or Secret) and a different approach
  to rate limits, the bound on requests in progress and the meeting cap,
  which are all exact only within one instance.
- TURN over TLS is wired for Traefik (the `IngressRouteTCP` component) and
  for an edge proxy (scenario B). Other controllers need their own TCP
  passthrough or SNI routing, or a separate IP address for TURN.
- Cloud load balancers often handle UDP poorly; on a home server, forward the
  media ports straight to the media node.
