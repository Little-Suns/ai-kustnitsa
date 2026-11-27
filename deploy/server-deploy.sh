#!/bin/sh
# Deploy of the stand, run by GitHub Actions (.github/workflows/cd.yml) over ssh. Installed once as
# /usr/local/bin/ai-kustnitsa-deploy and bound to the CD key in /root/.ssh/authorized_keys:
#   command="/usr/local/bin/ai-kustnitsa-deploy",restrict ssh-ed25519 AAAA… ai-kustnitsa-cd
# so the key can only do this, never a shell. Input:
#   SSH_ORIGINAL_COMMAND  "deploy <40-hex commit sha>"
#   stdin                 "<github user> <token>" — the run's GITHUB_TOKEN (packages: read), valid only during the job:
#                         no registry password is stored on the server.
# Manual run / rollback as root: echo "<user> <token with read:packages>" | SSH_ORIGINAL_COMMAND="deploy <sha>" ai-kustnitsa-deploy
set -euf # -f: the ssh command is split into words below, never glob-expanded

DIR=/opt/ai-kustnitsa
REGISTRY=ghcr.io
SERVICES="catalog knowledge agent chat-gateway manager-ui"

# shellcheck disable=SC2086 # split "deploy <sha>" into words on purpose
set -- ${SSH_ORIGINAL_COMMAND:-}
if [ "${1:-}" != deploy ] || ! printf '%s' "${2:-}" | grep -Eq '^[0-9a-f]{40}$'; then
  echo "usage: deploy <40-hex commit sha>" >&2
  exit 2
fi
SHA=$2
read -r GH_USER GH_TOKEN || { echo "stdin: <github user> <token>" >&2; exit 2; }

# One deploy at a time (the workflow has a concurrency group too).
exec 9>/var/lock/ai-kustnitsa-deploy.lock
flock -n 9 || { echo "another deploy is running" >&2; exit 75; }

cd "$DIR"
# Compose file, widget/ and docs of exactly the deployed commit; images of the same commit from GHCR.
git fetch -q origin
git checkout -q -B main "$SHA"

printf '%s' "$GH_TOKEN" | docker login "$REGISTRY" -u "$GH_USER" --password-stdin >/dev/null
trap 'docker logout "$REGISTRY" >/dev/null 2>&1 || true' EXIT

PREV=$(sed -n 's/^IMAGE_TAG=//p' .env)
if grep -q '^IMAGE_TAG=' .env; then
  sed -i "s/^IMAGE_TAG=.*/IMAGE_TAG=$SHA/" .env
else
  echo "IMAGE_TAG=$SHA" >> .env
fi

# shellcheck disable=SC2086 # service list
docker compose pull -q $SERVICES
docker compose up -d --no-build

# The gateway answers only after postgres, catalog, knowledge and agent are healthy (depends_on).
i=0
until curl -fsS http://127.0.0.1:5100/health >/dev/null 2>&1; do
  i=$((i + 1))
  if [ "$i" -ge 60 ]; then
    echo "chat-gateway is not healthy after 3 min; previous IMAGE_TAG=$PREV" >&2
    docker compose ps >&2
    exit 1
  fi
  sleep 3
done

# Keep the deployed and the previous tag (rollback without a pull), drop older tags of our images only:
# the host runs other projects, so no global docker image prune.
PREFIX=$(sed -n 's/^IMAGE_PREFIX=//p' .env)
if [ -n "$PREFIX" ]; then
  docker images --format '{{.Repository}}:{{.Tag}}' \
    | grep "^$PREFIX-" | grep -v ":$SHA\$" | { if [ -n "$PREV" ]; then grep -v ":$PREV\$"; else cat; fi; } \
    | xargs -r docker rmi >/dev/null 2>&1 || true
fi

docker compose ps --format '{{.Service}} {{.Status}}'
echo "deployed $SHA"
