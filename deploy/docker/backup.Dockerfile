# check=skip=ConsistentInstructionCasing
# sCalendarPlus backup image: pg_dump, encrypted with age, uploaded with rclone (deploy/backup/backup.sh).
# Build context: repository root. PostgreSQL major = the server's: pg_dump refuses newer servers.
#   docker build -f deploy/docker/backup.Dockerfile -t scalenderplus-backup .
# `from` in lower case on purpose: see worker.Dockerfile (checked by deploy/coolify/test-build.sh).

from postgres:19-alpine as runtime
ARG VERSION=0.0.0-dev
ARG REVISION=unknown
LABEL org.opencontainers.image.title="scalenderplus-backup" \
      org.opencontainers.image.description="sCalendarPlus encrypted database backups to S3" \
      org.opencontainers.image.source="https://github.com/VanDooProject/sCalendarPlus" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"

# The volume /backup takes over the owner of the directory. gosu (root to postgres in the base image's own entrypoint)
# is never used here and its old Go runtime has critical CVEs.
RUN apk add --no-cache age rclone \
    && rm /usr/local/bin/gosu \
    && mkdir /backup \
    && chown postgres:postgres /backup
COPY --chmod=755 deploy/backup/backup.sh /usr/local/bin/backup

USER postgres
VOLUME /backup
HEALTHCHECK --interval=5m --timeout=10s --start-period=30m --start-interval=10s --retries=2 CMD ["backup", "healthcheck"]
ENTRYPOINT ["backup"]
CMD ["loop"]
