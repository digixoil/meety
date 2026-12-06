# Test tool for ci/turn-check.sh. Toolchain and modules pinned (go.mod, go.sum).
ARG GO_IMAGE=golang:1.25.5-bookworm
FROM ${GO_IMAGE} AS build
WORKDIR /src
COPY go.mod go.sum main.go ./
RUN CGO_ENABLED=0 go build -trimpath -o /turn-probe .
FROM gcr.io/distroless/static-debian12:nonroot
COPY --from=build /turn-probe /turn-probe
ENTRYPOINT ["/turn-probe"]
