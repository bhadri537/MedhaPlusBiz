#!/usr/bin/env bash
# Hosts the WhatsApp app on a server where a Caddy container already handles HTTPS
# for another app. Caddy gets one extra site; its other sites are left as they are.
#
#   sudo bash deploy/server-setup.sh whatsapp.example.com
#
# It is safe to run again: secrets in .env are kept.
set -euo pipefail

DOMAIN="${1:-}"
PROJECT=medhaplus-whatsapp
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ENV_FILE="$ROOT/.env"
CONFIG=/etc/caddy/Caddyfile

say() { printf '\n==> %s\n' "$*"; }
die() { printf '\nSTOPPED: %s\n' "$*" >&2; exit 1; }

# ---------------------------------------------------------------- checks, before anything changes
[[ $EUID -eq 0 ]] || die "run this with sudo."
[[ $DOMAIN =~ ^[a-z0-9-]+(\.[a-z0-9-]+)+$ ]] || die "give the domain, for example: sudo bash deploy/server-setup.sh whatsapp.example.com"
for c in docker curl openssl python3; do command -v "$c" >/dev/null || die "$c is not installed."; done
docker compose version >/dev/null || die "Docker Compose is not installed."
getent ahostsv4 "$DOMAIN" >/dev/null || die "$DOMAIN has no DNS record yet. Try again in a few minutes."

CADDY=$(docker ps --filter publish=443 --format '{{.Names}}' | head -1)
[[ -n $CADDY ]] && docker exec "$CADDY" caddy version >/dev/null 2>&1 || die "port 443 is not served by a Caddy container. Nothing was changed."
NETWORK=$(docker inspect -f '{{range $n, $_ := .NetworkSettings.Networks}}{{println $n}}{{end}}' "$CADDY" | head -1)
[[ -n $NETWORK && $NETWORK != host ]] || die "$CADDY has no Docker network to join. Nothing was changed."
HOST_CONFIG=$(docker inspect -f '{{range .Mounts}}{{if eq .Type "bind"}}{{println .Destination .Source}}{{end}}{{end}}' "$CADDY" |
  awk -v f=$CONFIG '$1 == f { $1 = ""; print substr($0, 2) } $1 == "/etc/caddy" { $1 = ""; print substr($0, 2) "/Caddyfile" }' | head -1)
[[ -f $HOST_CONFIG ]] || die "could not find $CADDY's Caddyfile on this server. Nothing was changed."

# A reload applies the whole Caddyfile, so it must hold nothing that is not live already.
docker exec "$CADDY" cat $CONFIG | cmp -s - "$HOST_CONFIG" ||
  die "$HOST_CONFIG has changed since $CADDY started, so $CADDY still uses the old file. Nothing was changed."
LIVE=$(docker exec "$CADDY" wget -qO- http://127.0.0.1:2019/config/) || die "could not read $CADDY's running settings. Nothing was changed."
FROM_FILE=$(docker exec "$CADDY" caddy adapt --config $CONFIG --adapter caddyfile 2>/dev/null) || die "$HOST_CONFIG has an error. Nothing was changed."
python3 -c 'import json, sys; a, b = map(json.loads, sys.stdin.read().split("\0")); sys.exit(a != b)' < <(printf '%s\0%s' "$LIVE" "$FROM_FILE") ||
  die "$HOST_CONFIG has edits that $CADDY is not using yet. Nothing was changed."

if [[ -z "$(docker ps -q --filter label=com.docker.compose.project=$PROJECT)" ]]; then
  FREE=$(df --output=avail -BG / | tail -1 | tr -dc 0-9)
  (( FREE >= 5 )) || die "only ${FREE} GB of disk is free; the build needs about 5 GB. Nothing was changed."
fi

# ---------------------------------------------------------------- settings
# Until the real secret is known, a random one stands in, so the app rejects every webhook
# message. With an empty secret it would accept unsigned ones from anyone.
if [[ ! -f $ENV_FILE ]] || grep -q '^META_APP_SECRET=unset-' "$ENV_FILE"; then
  say "Meta app secret"
  echo "Find it in the Meta app under App settings > Basic > App secret. It is not shown as you paste it."
  echo "If you don't have it yet, just press Enter. You can run this script again to add it later."
  read -rsp "App secret: " APP_SECRET; echo
  [[ -n $APP_SECRET ]] || APP_SECRET="unset-$(openssl rand -hex 32)"
  [[ $APP_SECRET =~ ^(unset-[0-9a-f]{64}|[0-9a-f]{32})$ ]] || die "that does not look like an app secret (32 characters, 0-9 and a-f). Nothing was changed."
fi
if [[ ! -f $ENV_FILE ]]; then
  (umask 077; cat > "$ENV_FILE" <<ENV
COMPOSE_PROJECT_NAME=$PROJECT
COMPOSE_FILE=docker-compose.yml:deploy/docker-compose.server.yml
CADDY_NETWORK=$NETWORK
POSTGRES_PASSWORD=$(openssl rand -hex 24)
ENCRYPTION_KEY=$(openssl rand -base64 32)
HASHING_KEY=$(openssl rand -base64 32)
JWT_SIGNING_KEY=$(openssl rand -hex 32)
ADMIN_EMAIL=admin@medhaplus.local
ADMIN_PASSWORD=Mp-$(openssl rand -hex 12)
SAMPLE_DATA=false
DEFAULT_PROVIDER=deeplink
DEFAULT_COUNTRY=IN
PUBLIC_BASE_URL=https://$DOMAIN
META_ACCESS_TOKEN=
META_PHONE_NUMBER_ID=
META_APP_SECRET=$APP_SECRET
META_VERIFY_TOKEN=$(openssl rand -hex 24)
META_API_VERSION=v23.0
ENV
  )
else
  say "Keeping the settings in $ENV_FILE"
  [[ -z ${APP_SECRET:-} ]] || sed -i "s/^META_APP_SECRET=.*/META_APP_SECRET=$APP_SECRET/" "$ENV_FILE"
fi
grep -Eq '^META_APP_SECRET=.+' "$ENV_FILE" || die "META_APP_SECRET is empty in $ENV_FILE."
VERIFY_TOKEN=$(sed -n 's/^META_VERIFY_TOKEN=//p' "$ENV_FILE")
[[ -n $VERIFY_TOKEN ]] || die "META_VERIFY_TOKEN is empty in $ENV_FILE."

# ---------------------------------------------------------------- app
say "Building and starting the app (a few minutes the first time)"
cd "$ROOT"
docker compose up -d --build
UP=
for _ in $(seq 60); do
  # Asked from inside Caddy's container, so this also checks the network between them.
  docker exec "$CADDY" wget -qO /dev/null http://$PROJECT/health 2>/dev/null && UP=1 && break
  sleep 2
done
[[ $UP ]] || die "the app did not start, and Caddy was not changed. See: cd $ROOT && sudo docker compose logs api"

# ---------------------------------------------------------------- Caddy
if ! grep -qF "$DOMAIN" "$HOST_CONFIG"; then
  say "Adding https://$DOMAIN to $HOST_CONFIG"
  BACKUP="$ROOT/Caddyfile.backup"
  cp "$HOST_CONFIG" "$BACKUP"
  # Append and restore in place: Docker mounts the file itself, so a replaced file would go unseen.
  cat >> "$HOST_CONFIG" <<CADDYFILE

# WhatsApp app (added by $ROOT/deploy/server-setup.sh)
$DOMAIN {
	reverse_proxy $PROJECT:80
}
CADDYFILE
  if ! docker exec "$CADDY" caddy validate --config $CONFIG --adapter caddyfile >/tmp/$PROJECT-caddy.log 2>&1 ||
     ! docker exec "$CADDY" caddy reload --config $CONFIG --adapter caddyfile >>/tmp/$PROJECT-caddy.log 2>&1; then
    cat "$BACKUP" > "$HOST_CONFIG"
    tail -3 /tmp/$PROJECT-caddy.log >&2
    die "Caddy rejected the new site, so $HOST_CONFIG was put back. Your other sites are unaffected."
  fi
fi

# ---------------------------------------------------------------- the same check Meta makes
say "Getting the HTTPS certificate and checking the webhook the way Meta does (up to 2 minutes)"
ANSWER=
for _ in $(seq 24); do
  ANSWER=$(curl -fsS -m 10 "https://$DOMAIN/api/whatsapp/webhook?hub.mode=subscribe&hub.verify_token=$VERIFY_TOKEN&hub.challenge=medhaplus-ok" 2>&1 || true)
  [[ $ANSWER == medhaplus-ok ]] && break
  sleep 5
done
[[ $ANSWER == medhaplus-ok ]] || die "the webhook did not answer as expected (got: '${ANSWER:0:200}'). See: sudo docker logs --tail 30 $CADDY"

cat <<DONE

DONE. The app is live and the webhook address answers correctly.

  Callback URL:  https://$DOMAIN/api/whatsapp/webhook
  Verify token:  $VERIFY_TOKEN

Sign in at https://$DOMAIN as admin@medhaplus.local. To see the password (keep it private):
  sudo grep ADMIN_PASSWORD $ENV_FILE
DONE

if grep -q '^META_APP_SECRET=unset-' "$ENV_FILE"; then
  echo
  echo "STILL TO DO: the Meta app secret is missing, so WhatsApp messages from Meta are rejected."
  echo "Everything else works. To add the secret later, run this script again."
fi
