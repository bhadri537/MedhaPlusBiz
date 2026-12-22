#!/usr/bin/env bash
# Hosts the WhatsApp app on an Ubuntu server that already runs nginx and Docker
# (for example next to BigBlueButton), without touching the sites it already serves.
#
#   sudo bash deploy/server-setup.sh whatsapp.example.com
#
# It is safe to run again: secrets in .env and the certificate are kept.
set -euo pipefail

DOMAIN="${1:-}"
PORT="${APP_PORT:-8095}"
PROJECT=medhaplus-whatsapp
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ENV_FILE="$ROOT/.env"
SITE=/etc/nginx/sites-available/$PROJECT
LINK=/etc/nginx/sites-enabled/$PROJECT
WEBROOT=/var/www/$PROJECT
CERT=/etc/letsencrypt/live/$DOMAIN

say() { printf '\n==> %s\n' "$*"; }
die() { printf '\nSTOPPED: %s\n' "$*" >&2; exit 1; }

# ---------------------------------------------------------------- checks, before anything changes
[[ $EUID -eq 0 ]] || die "run this with sudo."
[[ $DOMAIN =~ ^[a-z0-9-]+(\.[a-z0-9-]+)+$ ]] || die "give the domain, for example: sudo bash deploy/server-setup.sh whatsapp.example.com"
for c in docker nginx curl openssl ss; do command -v "$c" >/dev/null || die "$c is not installed."; done
docker compose version >/dev/null || die "Docker Compose is not installed."
nginx -t 2>/dev/null || die "the current nginx configuration already has an error (see: sudo nginx -t). Nothing was changed."
ss -H -ltnp 'sport = :443' | grep -q nginx || die "port 443 is not served by nginx. Nothing was changed."
getent ahostsv4 "$DOMAIN" >/dev/null || die "$DOMAIN has no DNS record yet. Try again in a few minutes."
if ss -H -ltn "sport = :$PORT" | grep -q . && [[ -z "$(docker compose -p $PROJECT ps -q web 2>/dev/null)" ]]; then
  die "port $PORT is in use. Run again with another one: sudo APP_PORT=8096 bash deploy/server-setup.sh $DOMAIN"
fi
if [[ -z "$(docker compose -p $PROJECT ps -q web 2>/dev/null)" ]]; then
  FREE=$(df --output=avail -BG / | tail -1 | tr -dc 0-9)
  (( FREE >= 5 )) || die "only ${FREE} GB of disk is free; the build needs about 5 GB. Nothing was changed."
fi

# ---------------------------------------------------------------- settings
if [[ ! -f $ENV_FILE ]]; then
  say "Meta app secret"
  echo "Find it in the Meta app under App settings > Basic > App secret. It is not shown as you paste it."
  read -rsp "App secret: " APP_SECRET; echo
  [[ $APP_SECRET =~ ^[0-9a-f]{32}$ ]] || die "that does not look like an app secret (32 characters, 0-9 and a-f). Nothing was changed."
  umask 077
  cat > "$ENV_FILE" <<ENV
COMPOSE_PROJECT_NAME=$PROJECT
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
WEB_PORT=127.0.0.1:$PORT
META_ACCESS_TOKEN=
META_PHONE_NUMBER_ID=
META_APP_SECRET=$APP_SECRET
META_VERIFY_TOKEN=$(openssl rand -hex 24)
META_API_VERSION=v23.0
ENV
  umask 022
else
  say "Keeping the settings in $ENV_FILE"
  PORT=$(sed -n 's/^WEB_PORT=.*://p' "$ENV_FILE")
fi
# Without the secret the app would accept unsigned webhook calls from anyone.
grep -Eq '^META_APP_SECRET=.+' "$ENV_FILE" || die "META_APP_SECRET is empty in $ENV_FILE."
VERIFY_TOKEN=$(sed -n 's/^META_VERIFY_TOKEN=//p' "$ENV_FILE")
[[ -n $VERIFY_TOKEN ]] || die "META_VERIFY_TOKEN is empty in $ENV_FILE."

# ---------------------------------------------------------------- app
say "Building and starting the app (a few minutes the first time)"
cd "$ROOT"
docker compose -p $PROJECT up -d --build
for _ in $(seq 60); do
  curl -fsS -o /dev/null "http://127.0.0.1:$PORT/health" 2>/dev/null && UP=1 && break
  sleep 2
done
[[ ${UP:-} ]] || die "the app did not start. See: sudo docker compose -p $PROJECT logs api"

# ---------------------------------------------------------------- nginx and certificate
apply_site() { # reads the site from stdin; puts the old one back if nginx rejects it
  local old=""
  [[ -f $SITE ]] && old=$(mktemp) && cp "$SITE" "$old"
  cat > "$SITE"
  ln -sfn "$SITE" "$LINK"
  if ! nginx -t; then
    if [[ $old ]]; then cp "$old" "$SITE"; else rm -f "$LINK" "$SITE"; fi
    die "nginx rejected the new site, so it was removed. Your other sites are unaffected."
  fi
  systemctl reload nginx
  sleep 3 # a reload finishes in the background
}

HTTP_BLOCK="server {
    listen 80;
    listen [::]:80;
    server_name $DOMAIN;
    location /.well-known/acme-challenge/ { root $WEBROOT; }
    location / { return 301 https://\$host\$request_uri; }
}"
mkdir -p "$WEBROOT"

if [[ ! -f $CERT/fullchain.pem ]]; then
  say "Getting an HTTPS certificate from Let's Encrypt"
  command -v certbot >/dev/null || { apt-get update -q && apt-get install -y -q certbot; }
  apply_site <<<"$HTTP_BLOCK"
  certbot certonly --webroot -w "$WEBROOT" -d "$DOMAIN" --deploy-hook "systemctl reload nginx"
fi

say "Turning on https://$DOMAIN"
apply_site <<NGINX
$HTTP_BLOCK
server {
    listen 443 ssl;
    listen [::]:443 ssl;
    server_name $DOMAIN;
    ssl_certificate $CERT/fullchain.pem;
    ssl_certificate_key $CERT/privkey.pem;
    client_max_body_size 100m;
    location / {
        proxy_pass http://127.0.0.1:$PORT;
        proxy_set_header Host \$host;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto \$scheme;
        proxy_read_timeout 120s;
    }
}
NGINX

# ---------------------------------------------------------------- the same check Meta makes
say "Checking the webhook the way Meta does"
ANSWER=$(curl -fsS "https://$DOMAIN/api/whatsapp/webhook?hub.mode=subscribe&hub.verify_token=$VERIFY_TOKEN&hub.challenge=medhaplus-ok" || true)
[[ $ANSWER == medhaplus-ok ]] || die "the webhook did not answer as expected (got: '${ANSWER:0:200}')."

cat <<DONE

DONE. The app is live and the webhook answers correctly.

  Callback URL:  https://$DOMAIN/api/whatsapp/webhook
  Verify token:  $VERIFY_TOKEN

Sign in at https://$DOMAIN as admin@medhaplus.local. To see the password (keep it private):
  sudo grep ADMIN_PASSWORD $ENV_FILE
DONE
