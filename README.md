# MedhaPlus – WhatsApp Message Management & Automation Platform

A responsive web app and REST API to manage WhatsApp contacts, send personalised messages to contacts and groups, and extract channel messages into JSON/CSV — using only officially supported WhatsApp interfaces or user-controlled workflows.

- **Backend:** ASP.NET Core Web API on .NET 10 (LTS), EF Core, PostgreSQL
- **Frontend:** React 19 + TypeScript (Vite)
- **Deployment:** Docker Compose (PostgreSQL + API + nginx-served UI); cloud-ready (stateless API, config through environment variables)

## Architecture

Three containers, one database, no message broker or cache. The PostgreSQL tables double as the work queue.

```
 Browser (React SPA) ──┐
                       ├──▶ nginx (web) ──/api, /media, /swagger──▶ ASP.NET Core API ──▶ PostgreSQL
 External apps ────────┘                                             │  (JWT / API key)
   (X-Api-Key)                                                       │
                                                                     ├─ Background workers (same process)
                                                                     │   • MessageDispatcher  – sends queued messages, throttling, retries
                                                                     │   • WebhookDispatcher  – signed outgoing webhooks with retries
                                                                     │   • ExportScheduler    – scheduled JSON/CSV exports
                                                                     │   • ApiUsageTracker    – API usage statistics
                                                                     └─ WhatsApp providers (pluggable)
                                                                         • meta      – WhatsApp Cloud API (official)
                                                                         • deeplink  – wa.me click-to-chat, user sends manually
                                                                         • simulator – local testing
```

```
backend/
  src/MedhaPlus.Core/      domain, EF Core + migrations, services, providers, background workers (no web dependencies)
  src/MedhaPlus.Api/       controllers, auth (JWT + API keys), rate limiting, Swagger, exception handling
  tests/MedhaPlus.Tests/   unit tests + integration tests against a real PostgreSQL
frontend/                  React app (pages/, components/, api.ts)
samples/                   example contact and channel files for imports
docker-compose.yml
```

Design choices:

- **Database-backed queue.** Messages are rows with a status and `NextAttemptAt`. Workers claim due rows with `FOR UPDATE SKIP LOCKED`, so you can run several API instances without adding Redis or RabbitMQ. Crashed claims are recovered after 5 minutes.
- **Draft → preview → approve.** Bulk and group sends are created as drafts with every message rendered per recipient and compliance-checked; nothing is queued until someone approves. Approval schedules batches (`batchSize`, `batchDelaySeconds`, optional start time).
- **Providers behind one interface.** `IWhatsAppProvider` (send) and `IWhatsAppGroupProvider` (official groups). Adding another officially supported provider (e.g. a Meta Business Solution Provider) is one class plus one DI line in `ServiceCollectionExtensions`.

## Quick start (Docker)

```bash
cp .env.example .env          # set POSTGRES_PASSWORD, ENCRYPTION_KEY, HASHING_KEY, JWT_SIGNING_KEY, ADMIN_PASSWORD
docker compose up --build
```

- Web UI: http://localhost:8080 (sign in with `ADMIN_EMAIL` / `ADMIN_PASSWORD`)
- Swagger / OpenAPI: http://localhost:8080/swagger
- Health: http://localhost:8080/health

With `SAMPLE_DATA=true` the app starts with demo contacts, groups, templates and two channels with messages. Migrations run automatically on start-up (`Database:MigrateOnStartup`).

## Local development

Prerequisites: .NET 10 SDK, Node 22, PostgreSQL 15+.

```bash
# database
createuser -P medhaplus      # password: medhaplus
createdb -O medhaplus medhaplus

# API on http://localhost:8080 (Development settings: simulator provider, sample data, admin@medhaplus.local / Admin@12345)
cd backend/src/MedhaPlus.Api
dotnet run

# UI on http://localhost:5173 (proxies /api to the API)
cd frontend
npm install
npm run dev
```

New migration: `dotnet ef migrations add <Name> -p src/MedhaPlus.Core -s src/MedhaPlus.Api -o Data/Migrations` (from `backend/`).

## What works without Meta, and what needs Meta API access

| Feature | Without Meta | Needs WhatsApp Cloud API (Meta) |
|---|---|---|
| Contacts: create, edit, import CSV / Excel / vCard, groups, tags, consent, opt-out | ✅ | |
| Templates with placeholders, preview, approval workflow | ✅ | |
| Bulk / group messaging via **click-to-chat** (`deeplink`): app prepares a personalised `wa.me` link per recipient, you press send in WhatsApp and confirm | ✅ any personal or business WhatsApp account | |
| App-managed groups (individual personalised message to each member) | ✅ | |
| Channel reader: import user-authorised exports (WhatsApp "Export chat" .txt, JSON, CSV), filters, categories, JSON/CSV export, scheduled exports | ✅ | |
| REST API, API keys, outgoing webhooks, dashboard, reports | ✅ | |
| **Automated** sending with throttled batches and retries | (simulator only) | ✅ |
| Delivery receipts (sent / delivered / read / failed) | | ✅ via webhook |
| Media attachments sent as WhatsApp media (image, video, document) | link added to text | ✅ |
| Incoming messages, automatic STOP opt-out from replies | | ✅ via webhook |
| Meta-approved message templates (required outside the 24-hour service window) | | ✅ |
| Real WhatsApp groups with invite links (Groups API) | | ✅ Official Business Account required; max 8 participants per group |
| Reading channels you follow automatically | ❌ not offered by any official API | ❌ – use exports |

### Connecting the WhatsApp Cloud API

1. Create a Meta app with the WhatsApp product, add a business phone number and create a permanent (system user) access token.
2. Set `META_ACCESS_TOKEN`, `META_PHONE_NUMBER_ID`, `META_APP_SECRET`, `META_VERIFY_TOKEN` in `.env` (or `WhatsApp:Meta:*` in appsettings) and `DEFAULT_PROVIDER=meta`.
3. In the Meta app's WhatsApp → Configuration, set the callback URL to `https://<your-host>/api/whatsapp/webhook` with your verify token and subscribe to `messages` (and the `group_*` fields if you use groups). Incoming calls are verified with `X-Hub-Signature-256`.
4. `PUBLIC_BASE_URL` must be publicly reachable so Meta can download uploaded attachments from `/media/...`.

### Hosting on a server where Caddy already handles HTTPS

`deploy/server-setup.sh` puts the app on its own HTTPS subdomain, next to another app whose Caddy container serves ports 80 and 443. Point the subdomain's DNS at the server, then run:

```bash
sudo bash deploy/server-setup.sh whatsapp.example.com
```

It asks for the Meta app secret (press Enter to add it later by running the script again), generates all other secrets into `.env`, adds one site to the existing Caddyfile, checks the webhook and prints the callback URL and verify token for Meta. If the other app's deployment replaces its Caddyfile, run the script again or add the site to that app's own copy.

## Contact review and automatic groups

- **Upload:** name, phone, email, city or district, state, pincode, address, school class, degree, subject, father's name, date of birth and gender have their own fields. Every other column is kept as a custom field, and any field can be shown with **Columns** on the Contacts page. Address, father's name and date of birth are encrypted at rest.
- **No duplicates:** a phone number or email can belong to one contact only. Uploading a known number updates that contact.
- **Review:** new contacts, and contacts that an upload changes, are "In review". Editing the name, phone or email does the same. An admin marks them as verified, which checks the phone and email again and records who verified them and when. A contact with an invalid phone or email can't be verified. The email check covers the format and common typing mistakes, not whether the mailbox exists.
- **Automatic groups:** there are two sets. Mail groups hold contacts with a valid email address, and phone groups hold contacts with a valid phone number. Each set has groups by city, school class and degree, so a contact can be in several. A city or degree needs `Messaging:AutoGroupMinSize` contacts (5 by default) for its own group. Smaller cities are combined by state, and smaller degrees go into "Other degrees". The groups are updated after an upload, or with **Automatic groups** on the Groups page. Groups made by hand are not changed. WhatsApp messages can't be sent to a mail group.
- **WhatsApp on Send messages:** phone numbers that are not in the contact list can be typed in; the opt-out list applies to them. The message box has WhatsApp formatting, emoji and one picture, which WhatsApp shows above the text. Click-to-chat links cannot carry a picture, so the campaign page copies it to the clipboard for each person, to paste in WhatsApp. When the Cloud API is set up it is chosen first and sends by itself after approval. WhatsApp reports numbers that are not on WhatsApp, and text outside the 24-hour window, only through the webhook, so without a public webhook address these messages stay "Sent".
- **Forward a message:** on **Send messages**, **Forward a message** picks one earlier message (sent, received, or from an imported channel) and puts its text and file into the new message for the selected groups and people. Neither the Cloud API nor click-to-chat has a forward function, so it goes out as a new message without the "Forwarded" label, and the 24-hour rule, consent and opt-outs apply as usual. A campaign keeps its placeholders, and a Meta-approved template stays a template. Files of received and channel messages are not stored, so only their text is forwarded.
- **Email to a group:** on **Send messages**, choose **Email (SMTP)**, pick the groups and put each group, or single people, in To, Cc or Bcc (Bcc is the default). It uses the SMTP settings below. People who are not in the contact list can be typed in; the opt-out list applies to them too, but there is no consent record to check. The message can have formatting, links and pictures (drop, paste or choose them), which are embedded in the email. The attachment and pictures can be 18 MB together. Everyone gets the same email, so personal placeholders need a fallback such as `{FirstName|there}`. Large groups are split into several emails (50 people each by default, 100 at most). People without a valid email or consent, and people who opted out, are left out. "Sent" means that the email service accepted the email; later bounces are not reported here. Shared emails ask people to unsubscribe by reply, so use **Opt out** on the contact when someone does.

## Tutor recruitment

The **Tutor recruitment** page sends recruitment advertisements by email and WhatsApp to a separate list of tutors. It uses the same database, encryption, templates, sign-in and opt-out list as the rest of the app. Viewing needs any role; every change needs the Admin role.

- **Contacts:** add, import (CSV, Excel, vCard) or copy from the Contacts page. Invalid emails and Indian mobile numbers are kept and flagged with a suggested correction, and are never messaged.
- **Email:** sent in the background through any SMTP service. Set `SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`, `SMTP_PASSWORD` and `EMAIL_FROM` in `.env`. The connection must be encrypted (port 465, or STARTTLS on other ports). Every email has an unsubscribe link, which uses `PUBLIC_BASE_URL`. Temporary errors are tried 3 times. `EMAIL_MAX_PER_MINUTE` counts people, so an email to 50 people uses 50.
- **Bounces:** an address refused while sending is marked invalid at once. Bounces that arrive later are only known if the email service reports them: set `EMAIL_EVENTS_TOKEN`, then point the Brevo or SendGrid webhook at `/api/recruitment/email-events?token=<token>`. With a plain mailbox, later bounces arrive as emails in that mailbox.
- **WhatsApp:** each message opens `https://wa.me/91…` with the text filled in. The admin sends it in WhatsApp and then confirms the result. Opening a link is recorded as "Link opened", never as sent.
- **Batches:** up to 10 contacts, then a delay (5 minutes by default) counted from the last message opened. The limit of 100 to 500 WhatsApp messages applies to any 24 hours. The server enforces all three. One WhatsApp send can be in progress at a time.
- **Safeguards:** consent is required (`Messaging:RequireConsent`), opt-outs cover both channels and survive deleting the contact, and the same address is not messaged twice on a channel within the duplicate period (7 days by default). These are checked again at the moment of sending. A STOP reply to a personal WhatsApp account is not seen by the app, so use **Opt out** on the contact.

## REST API

Interactive documentation is at `/swagger`. All endpoints are under `/api` and accept either:

- `Authorization: Bearer <jwt>` from `POST /api/auth/login`, or
- `X-Api-Key: mpk_…` created by an admin under **Settings & API → API keys** (role Operator or Viewer recommended).

| Area | Endpoints |
|---|---|
| Contacts | `GET/POST /api/contacts`, `GET/PUT/DELETE /api/contacts/{id}`, `POST /api/contacts/import` (multipart), `GET /api/contacts/fields`, `POST /api/contacts/verify` / `return-to-review` (Admin), `POST /api/contacts/{id}/opt-out` / `opt-in`, `POST /api/contacts/bulk-delete`, `GET /api/contacts/export` |
| Groups | `GET/POST /api/groups`, `GET/POST /api/groups/automatic` (preview / apply), `PUT/DELETE /api/groups/{id}`, `GET/POST /api/groups/{id}/members`, `POST /api/groups/{id}/members/remove`, `POST /api/groups/{id}/send`, `POST /api/groups/{id}/invite`, `POST /api/groups/{id}/invite-link` |
| Templates | `GET/POST /api/templates`, `PUT/DELETE /api/templates/{id}`, `POST /api/templates/render` |
| Individual messages | `POST /api/messages/send`, `GET /api/messages` (history + status filters), `GET /api/messages/{id}`, `GET /api/messages/forwardable?source=Sent\|Received\|Channel`, `GET /api/messages/manual-queue`, `POST /api/messages/{id}/manual-confirm`, `POST /api/messages/retry-failed` |
| Bulk / group campaigns | `POST /api/campaigns` (`?autoApprove=true` to skip the review step), `GET /api/campaigns/{id}/messages` (preview), `POST /api/campaigns/{id}/approve`, `/cancel`, `/retry-failed`, `GET /api/campaigns/{id}/report?format=csv|json` |
| Incoming & channels | `GET /api/messages/incoming`, `GET/POST /api/channels`, `POST /api/channels/{id}/import`, `GET /api/channels/messages`, `GET /api/channels/stats` |
| Exports | `GET /api/exports/{dataset}?format=json|csv` (`channel-messages`, `outbound-messages`, `inbound-messages`, `contacts`), `GET /api/messages/export`, `GET /api/channels/messages/export`, export schedules under `/api/exports/schedules`, files under `/api/exports/files` |
| Tutor recruitment | `/api/recruitment/contacts` (list, create, update, `/bulk`, `/import`, `/import-existing`), `POST /api/recruitment/send/preview`, `POST /api/recruitment/send`, `GET /api/recruitment/whatsapp-queue`, `POST /api/recruitment/messages/{id}/open-link` and `/result`, `POST /api/recruitment/messages/retry`, `GET /api/recruitment/messages`, `/summary`, `/audit`, `/settings` |
| Reports | `GET /api/dashboard`, `GET /api/dashboard/report?format=csv|json` |
| Admin | `/api/users`, `/api/api-keys`, `/api/webhooks`, `/api/providers`, `/api/compliance` |

Example – send a personalised message from another application:

```bash
curl -X POST http://localhost:8080/api/messages/send \
  -H "X-Api-Key: $MEDHAPLUS_KEY" -H "Content-Type: application/json" \
  -d '{"phone":"+919840000001","name":"Asha","body":"Hi {Name}, your order is ready.","provider":"meta"}'
```

Example – bulk send to a group, approved immediately, 50 messages every 2 minutes:

```bash
curl -X POST "http://localhost:8080/api/campaigns?autoApprove=true" \
  -H "X-Api-Key: $MEDHAPLUS_KEY" -H "Content-Type: application/json" \
  -d '{"name":"Festival offer","templateId":"<template-id>","groupIds":["<group-id>"],"batchSize":50,"batchDelaySeconds":120}'
```

### Placeholders

`{Name}`, `{FirstName}`, `{City}`, `{Email}`, `{Phone}` and any custom contact field (`{Company}`, imported from a "Company" column). Fallbacks: `{City|your city}`. Literal braces: `{{` and `}}`. Missing values are listed in the preview.

### Outgoing webhooks

Subscribe a URL to `message.status`, `message.received`, `campaign.completed`, `contact.opted_out` (or `*`). Each POST has a JSON body `{ id, event, createdAt, data }` and these headers:

- `X-MedhaPlus-Event`, `X-MedhaPlus-Delivery`
- `X-MedhaPlus-Signature: sha256=<hex HMAC-SHA256 of the raw body with your subscription secret>`

Failed deliveries are retried with exponential backoff (6 attempts).

### Rate limits, retries, errors

- Per caller (API key, user or IP) fixed-window limits: `RateLimiting:PermitPerMinute` overall and `RateLimiting:SendPermitPerMinute` for send endpoints; 429 when exceeded.
- The dispatcher caps throughput with `Messaging:MaxMessagesPerMinute` and retries transient provider errors (`MaxAttempts`, exponential backoff from `RetryBaseSeconds`). The Meta HTTP client also uses the standard .NET resilience handler.
- Errors are RFC 7807 problem details (`400` validation, `404`, `409` conflict, `401/403`).

## Security and compliance

- **Encryption at rest:** contact phone numbers and emails, inbound sender numbers, outbound recipients and webhook secrets are encrypted with AES-256-GCM (`Security:EncryptionKey`). Phone lookups and uniqueness use a keyed HMAC (`Security:HashingKey`), so numbers are never stored in plain text.
- **Credentials:** passwords hashed with ASP.NET Core Identity's PBKDF2 hasher; API keys stored as SHA-256 hashes and shown once; Meta tokens and keys come from configuration/environment, never the database.
- **Roles:** Admin (everything), Operator (contacts and sending), Viewer (read-only).
- **Consent and opt-out:** by default only contacts with recorded consent are messaged (`Messaging:RequireConsent`). Consent is ticked in advance for new contacts and uploads, so untick it for people who have not agreed; a "no" in the file's Consent column always counts. Opt-outs go to a suppression list keyed by phone hash that survives contact deletion; STOP / UNSUBSCRIBE replies opt out automatically; queued messages to an opted-out number are skipped.
- **No unwanted or duplicate messages:** identical text to the same number within `Messaging:DuplicateWindowHours` (24h) is skipped; every bulk send needs explicit approval (or an explicit `autoApprove` from an API caller).
- **Platform policies:** the app never automates WhatsApp Web or uses unofficial libraries. Automated sending only goes through the official Cloud API; otherwise the user sends each message themselves through click-to-chat links. Channel data comes only from exports the user is entitled to make.

Production checklist: use long random keys (`openssl rand -base64 32`), keep `.env` out of source control, put the web container behind HTTPS, and back up the `db-data` volume. Rotating `ENCRYPTION_KEY` or `HASHING_KEY` makes existing data unreadable, so keep them safe.

## Configuration reference

All settings live in `backend/src/MedhaPlus.Api/appsettings.json` and can be overridden with environment variables (`Section__Key`).

| Setting | Default | Purpose |
|---|---|---|
| `ConnectionStrings:Default` | local PostgreSQL | Database |
| `Security:EncryptionKey`, `Security:HashingKey` | – (required) | Field encryption and lookup hashing |
| `Jwt:SigningKey` | – (required, ≥ 32 chars) | JWT signing |
| `Seed:AdminEmail`, `Seed:AdminPassword`, `Seed:SampleData` | | First admin user and demo data |
| `Messaging:DefaultProvider` | `deeplink` | `meta`, `deeplink` or `simulator` |
| `Messaging:DefaultCountry` | `IN` | Region for numbers without a country code |
| `Messaging:RequireConsent`, `DuplicateWindowHours` | `true`, `24` | Compliance rules |
| `Messaging:MaxMessagesPerMinute`, `MaxAttempts`, `RetryBaseSeconds`, `MaxBatchSize` | `60`, `4`, `30`, `500` | Throughput and retries |
| `WhatsApp:Meta:*` | empty | Cloud API credentials, API version, webhook verify token and app secret |
| `Email:*` | empty | SMTP service for tutor recruitment; `Email:MaxPerMinute` (20) sets the pace |
| `Channels:Categories` | Jobs, Offers, Events, News | Keyword rules for channel message categories |
| `Storage:MediaPath`, `Storage:ExportPath` | `data/…` | Uploaded media and scheduled export files |
| `Workers:Enabled` | `true` | Run background workers in this instance |

## Tests

```bash
cd backend && dotnet test        # needs PostgreSQL; set MEDHAPLUS_TEST_DB to override the server connection
cd frontend && npm test
```

The integration tests start the real API with `WebApplicationFactory`, create a throw-away database, and cover authentication and roles, encryption at rest, CSV import, the full draft → approve → send → delivered/read flow with consent, opt-out and duplicate checks, API-key access and the click-to-chat workflow, channel import/filter/export, Meta webhook signature verification and STOP handling, outgoing webhooks and scheduled exports. CI runs both suites on every pull request (`.github/workflows/ci.yml`).
