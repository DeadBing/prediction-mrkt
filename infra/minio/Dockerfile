FROM golang:1.26.9-alpine AS compiler
RUN apk add --no-cache ca-certificates git
ENV CGO_ENABLED=0 GOBIN=/out GOMAXPROCS=4

FROM compiler AS server-build
# Official MinIO RELEASE.2025-10-15T17-29-55Z.
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build \
    go install -trimpath github.com/minio/minio@9e49d5e7a648f00e26f2246f4dc28e6b07f8c84a

FROM compiler AS client-build
# Official mc RELEASE.2025-08-13T08-35-41Z.
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build \
    go install -trimpath github.com/minio/mc@7394ce0dd2a80935aded936b09fa12cbb3cb8096

FROM alpine:3.23 AS client
COPY --from=client-build /etc/ssl/certs/ca-certificates.crt /etc/ssl/certs/ca-certificates.crt
COPY --from=client-build /out/mc /usr/local/bin/mc
ENTRYPOINT ["mc"]

FROM alpine:3.23 AS server
COPY --from=server-build /etc/ssl/certs/ca-certificates.crt /etc/ssl/certs/ca-certificates.crt
COPY --from=server-build /out/minio /usr/local/bin/minio
ENTRYPOINT ["minio"]
