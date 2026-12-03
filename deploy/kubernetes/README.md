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
    secrets.properties.example  LiveKit API key and secret, optional creation code
    livekit.yaml.example      LiveKit configuration (stored as a Secret)
  components/traefik-turn-tls/  optional TURN over TLS on 443 through Traefik
```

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
  instead. Use `/health/ready` (which checks that LiveKit is reachable) for
  monitoring.
- **Network policies:**
  - LiveKit signaling and its management API accept connections only from the
    app and the ingress controller's namespace. Its media ports are open.
  - The policies take effect only if the network plugin enforces them (k3s
    does by default).
- **Pod Security:** the namespace enforces `privileged`, because the
  `baseline` and `restricted` profiles forbid `hostPort`. It warns and audits
  against `restricted`, so any other gap is reported. Everything apart from
  LiveKit's host ports meets the `restricted` profile.

## Prerequisites

1. **Cluster:** Kubernetes 1.29 or later, with an ingress controller that
   supports WebSocket. The example assumes Traefik, the k3s default.
   - Without cert-manager, remove the annotation in the overlay and create the
     TLS secrets `meety-meet-tls` and `meety-rtc-tls` yourself.
   - The cluster needs a default StorageClass for the 16 MiB key ring PVC.
2. **DNS:** `meet.<domain>` and `rtc.<domain>` (and `turn.<domain>` with the
   TURN component) resolve to the ingress address.
3. **Media node:** label it with `kubectl label node <node> meety.media=true`.
   - Forward TCP 7881 and UDP 7882 (and UDP 3478 with TURN) from the public
     address to that node, and allow them in its firewall.
   - The ports must be free on the node, and the network plugin must support
     `hostPort` (portmap); k3s, Calico and Cilium do.
4. **Image access:** the app image `registry.digixoil.se/meety:0.1.1` is set
   under `images:` in the overlay; point it at your own registry if needed. For
   a private registry, add an image pull secret to the `meety` Deployment.

## Install

```sh
cp -r deploy/kubernetes/overlays/example my-meety     # keep it next to base/ or fix the ../../ paths
cd my-meety
docker run --rm livekit/livekit-server:v1.13.11 generate-keys
cp secrets.properties.example secrets.properties      # the key pair; optional creation code
cp livekit.yaml.example livekit.yaml                  # the same key pair under keys:
$EDITOR config.properties kustomization.yaml          # host names, proxy network, ingress settings
kubectl kustomize . | less                            # review what will be applied
kubectl apply -k .
kubectl -n meety rollout status deploy/livekit
kubectl -n meety rollout status deploy/meety
```

The files `secrets.properties` and `livekit.yaml` are ignored by git; keep
them out of version control, or replace the generators with a secrets tool
(Sealed Secrets, External Secrets, SOPS).

Settings to check:

| Setting | Where | Value |
|---|---|---|
| Public URLs | `config.properties` | `https://meet.<domain>` and `wss://rtc.<domain>`, without a port, path or trailing slash (the ingress host names are cut from them) |
| Trusted proxy network | `config.properties` | the pod network of the ingress controller (k3s: `10.42.0.0/16`); client addresses forwarded by anything else are ignored |
| Ingress class, TLS issuer | `kustomization.yaml` patches | your controller and cert-manager issuer |
| Ingress controller namespace | `kustomization.yaml` patches | where its pods run (k3s: `kube-system`) |
| Public media address | `livekit.yaml` | `use_external_ip: true` finds it with STUN; on a LAN-only cluster set `node_ip` |
| Creation code | `secrets.properties` | at least 8 characters before the address is shared |

Every variable is described in `doc/configuration.md`, and the LiveKit settings
mirror `LIVEKIT_CONFIG` in `../compose/compose.yaml`. Changing a value in the
generated ConfigMap or Secrets changes their name hash, so `kubectl apply -k .`
restarts exactly the pods that use them.

## Check the deployment

```sh
curl -fsS https://meet.<domain>/health/ready              # 200: app up and LiveKit reachable
curl -fsS https://meet.<domain>/system/component-identity # version and commit
curl -s -o /dev/null -w '%{http_code}\n' -X POST https://rtc.<domain>/twirp/livekit.RoomService/ListRooms   # 404
kubectl -n meety logs deploy/livekit | grep -o '"nodeIP":"[^"]*"'   # the public address, not a private one
```

Then hold a call between a computer and a phone on mobile data (the real-device
checks in `doc/manual-testing.md`).

## Upgrade, roll back, remove

| Task | How |
|---|---|
| Upgrade the app | set the new `newTag` under `images:` (read the CHANGELOG upgrade notes), `kubectl apply -k .`, check as above. Meetings continue, since only the app restarts |
| Upgrade LiveKit | change the `livekit` image in the overlay's `images:` and compare `livekit.yaml` with the newest example. LiveKit restarts and active meetings end |
| Roll back | set the previous `newTag` and `kubectl apply -k .` (keep the overlay in version control to have the history). `kubectl -n meety rollout undo deploy/meety` also works, but the next `apply` reverts it |
| Rotate the LiveKit keys | new pair in both `secrets.properties` and `livekit.yaml`, `kubectl apply -k .`; both pods restart and active meetings end |
| Remove | `kubectl delete -k .` deletes everything, including the key ring PVC (saved names reset) |

## Limits of this example

- One app replica and one LiveKit node. Several app replicas would need a
  shared key ring (ReadWriteMany volume or Secret) and a different approach
  to rate limits.
- TURN over TLS is wired for Traefik only (the `IngressRouteTCP` in the
  component). Other controllers need their own TCP passthrough or SNI routing,
  or a separate IP address for TURN.
- Cloud load balancers often handle UDP poorly; on a home server, forward the
  media ports straight to the media node.
