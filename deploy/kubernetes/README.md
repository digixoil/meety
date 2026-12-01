# Kubernetes (planned)

Reserved for the Kubernetes deployment of the Meety stack: the application and
its LiveKit server deployed together, with ingress for `meet.*`, `rtc.*` and
`turn.*`. Until it exists, use the Docker Compose stack in `../compose/`.

What the application already provides for it: configuration only through
environment variables, `/health/live` and `/health/ready` probes, a non-root
read-only container, graceful shutdown, and a configurable key ring path
(`Meety__DataProtection__KeysPath`, to be backed by a Secret or volume).
Known LiveKit constraints to settle then: host networking for media ports (one
LiveKit pod per node), the node's public IP advertisement, and TURN/TLS
alongside the ingress controller on port 443.
