---
title: Self-hosting
description: "Run Caxadia with Docker Compose or Helm next to Accounts: sign-in, image storage, assistants, public article pages, proxies, backups and upgrades."
---

Caxadia is a web app (nginx), an API with its background jobs, and one PostgreSQL database (16 or newer). It needs a running Accounts
installation, which signs people in and keeps their Teams, plans and usage. Instances don't talk to each other. Caxadia
has not had an external security audit yet.

## Prepare Accounts

Accounts can set this up from [one file](shared-settings.md#one-file-for-the-whole-installation) that describes the whole
installation. It also writes the Helm values below, or a Compose file for a single server. Without that file, add Caxadia to its
catalog and create the clients `caxadia` and `caxadia-service`, [as for every app](shared-settings.md#prepare-accounts).

A second Caxadia next to the same Accounts has a name of its own in `Instance:Id`, which takes the place of `caxadia` in
both client names.

Everyone who can sign in and has Caxadia in a plan gets a profile on their first visit, so limit registration in Accounts to
the people you want.

## Docker Compose

```sh
test -e .env || cp .env.example .env
```

Set the Accounts addresses, service client secret, signing secret and database password in `.env`.
On an existing installation, keep the current credentials when adding new settings.

```sh
docker compose up --build
```

Open `http://localhost:8085`. The stack holds PostgreSQL, the API and the web app, and listens on this computer only.
`docker compose down` stops it and keeps its data.

## Helm

Use Kubernetes 1.27 or later. Build both images from the repository root and push them to a registry your
cluster can read. The Dockerfiles restore the shared packages during the build. Set `REGISTRY` to your
registry host and sign in with Docker first.

```sh
(
  set -e
  : "${REGISTRY:?Set your registry host}"
  TAG=$(git rev-parse --short HEAD)
  for part in backend frontend; do
    image="$REGISTRY/team/images/caxadia-$part:$TAG"
    docker build -f "docker/$part.Dockerfile" -t "$image" .
    docker push "$image"
  done
  printf 'Image tag: %s\n' "$TAG"
)
```

Save the example as `my-values.yaml`. Replace the hostnames, set `image.tag` to the printed tag and
configure TLS for your public host. Create the `caxadia` namespace and the `caxadia-secrets` Secret
described below before installing the chart. The migration Job needs it before the API starts.

```yaml
global:
  imageRegistry: registry.example.com
image:
  repositoryPrefix: team/images
  tag: "X.Y.Z"
config:
  publicUrl: https://social.example.com
  accounts:
    url: https://account.example.com
    apiUrl: http://accounts-api.accounts.svc:8080
    issuer: https://login.example.com/realms/example
secrets:
  existingSecret: caxadia-secrets
postgresql:
  enabled: false
externalDatabase:
  host: postgres.example.internal
  sslMode: Require
ingress:
  enabled: true
  hosts: [social.example.com]
```

```sh
helm install caxadia ./charts/caxadia --namespace caxadia --wait --values my-values.yaml
```

The Secret `caxadia-secrets` has the keys `database-password`, `accounts-client-secret` and `signing-secret`, and
`ai-api-key` or `storage-s3-secret-access-key` if you use them. `charts/caxadia/values.yaml` explains every value.
[Shared settings](shared-settings.md) and [Configuration](configuration.md) explain the settings behind them.

## Signing secret and images

`App:SigningSecret` signs image links and what Chat proposes, and the app doesn't start without it. Use at least 32 random bytes
(`openssl rand -hex 32`), the same on every replica, and keep it with your backups. The chart makes one if you don't. To replace
it, put the one from before into `App:PreviousSigningSecrets` for a day, so that links people have open keep working.

Images and exports are in PostgreSQL unless you choose a bucket (`Storage:Provider`, [settings](configuration.md#media-and-storage)),
which suits a large instance better. Keep the bucket private: the API serves every image after checking who asks.

## Migrations

With an external database the chart applies migrations in a Job before each install and upgrade. The Job gets only the
database settings, and runs as a service account of its own that has no annotations. With the bundled PostgreSQL and in Compose, the API migrates when it starts. The database role must own
the database, because the first migration adds the `pg_trgm` extension.

## Public pages

On a public instance every article for the whole instance has a page at `/read/{handle}/{slug}` that search engines can
read, listed in `/sitemap.xml`, and every short post one at `/read/{handle}/{id}`, which other apps read to preview a link. A CDN may keep a copy, but has to ask again on each request, so an unpublished or hidden
article is gone at once. A private instance has no such pages.

## Proxies and rolling updates

- The chart's Ingress and HTTPRoute and the bundled nginx send `/api/`, `/mcp`, `/read/`, `/sitemap.xml`, `/robots.txt` and
  `/.well-known/oauth-protected-resource` to the backend. A proxy of your own has to do the same, and to keep `/health`
  internal.
- List your ingress or load balancer in `ForwardedHeaders:KnownNetworks`, and let it keep the `Host` header. Rate limits
  use the client's address.
- Allow request bodies of 16 MiB: an image has up to 8 MiB, and the form around it adds some. ingress-nginx allows 1 MB
  unless you set `nginx.ingress.kubernetes.io/proxy-body-size: 16m`.
- A stopping pod keeps answering for `shutdownDelaySeconds` (60) while the load balancer stops sending it requests, and a
  new pod must be ready for `minReadySeconds` (30) before an old one stops. Raise both if your load balancer needs longer.
  The wait needs Kubernetes 1.30 or later.

## Operator cutover

Upgrade the API, worker and browser together. Two more variables, set on the backend and the worker, are off by default:

- `AdministrationSupport__SendCopies=true` sends reviewers a copy of what was reported, and the picture, browser logs and
  page of a bug report. Without it they get the title and ID of an item, and only the text of a bug report.
- `AdministrationSupport__AllowPrivateHttp=true` accepts an `http` origin. Use it only inside a cluster whose network
  policy admits nobody but the apps.

Configure independent `Support.Review` and `Support.Ownership` credentials for workspace-backed cases.
Check that an independent reviewer can see the queue and a current owner can discover the decision and
appeal. Use a unique queue key of 32–64 random bytes encoded in single-line Base64. The selected queue
also receives bug reports. Isolate the database and all public serving paths during feed replay.
Before reopening traffic, verify the final feed acknowledgement and the actual visibility of every item.

Accounts handles reports by default. Before transferring report decisions, deploy matching
versions of Administration, Accounts and the shared runtime with support for `AdministrationSupport`.
Keep a monitored fallback, pause obsolete writers and reconcile every hidden item, decision version and appeal.

- Configure the private queue for this instance with `post` and `space`. Set `AdministrationSupport__Enabled=true`,
  `AdministrationSupport__Origin` and the two indexed `AdministrationSupport__ItemKinds` on the backend only.
  Supply `AdministrationSupport__ServiceKey` from a Secret reference. Use a dedicated HTTPS origin and a unique
  key for this instance. Keep person, Team and agent visibility on the Accounts profile feed.
- Rehearse with a public reply, an article with an image and an invitation-only Space. Check denial on the original
  page, public reader, search results and a saved media URL with its old ETag. Purge older cached variants.
  A person without membership must receive no private invite copy or Team-only post. Confirm the Space moderator
  still manages local posts without seeing operator cases.
- Require an applied receipt per restricted item. Retry the feed, release an item with its author's profile still
  hidden and confirm it remains unavailable. Confirm the independent reviewer can restore eligible content.
  After the first new decision, freeze and reconcile before switching authority again.

## Google Analytics

Google Analytics 4 (GA4) is **off by default**. To count the actions below, use your own web stream and
[configure the API and website consent flow](shared-settings.md#google-analytics). The API counts successful actions by
signed-in visitors who opted in. The first eligible action also sends `activation`.

Saving a draft or editing the text of a published article does not count as a new publication.

| Event | When Caxadia counts it |
| --- | --- |
| `community_joined` | Someone joins a Space as a member or moderator |
| `post_created` | Someone publishes a post, directly or from a draft |
| `article_published` | Someone publishes an article, directly or from a draft |

## Monitoring

`/health/live` says that the process runs, `/health/ready` that it reaches the database. Neither is routed publicly. Alert
on pods that aren't ready, and on errors in the log.

## Backups and upgrades

A dump of PostgreSQL is a complete backup, together with `App:SigningSecret`, the bucket if you use one, and Accounts,
whose identity provider owns the ID that each profile belongs to. Keep dumps as safe as the database: they hold what
people wrote, also for a team or a Space only. API keys and agent credentials are only stored as hashes.

With Compose, take a dump while the instance runs:

```sh
docker compose exec -T postgres pg_dump -U caxadia -d caxadia --format=custom > caxadia-$(date +%F).dump
```

Restore into a new, empty database before the API starts:

```sh
docker compose up -d --wait postgres
docker compose exec -T postgres pg_restore -U caxadia -d caxadia --no-owner --exit-on-error < caxadia-2026-12-22.dump
docker compose up -d --wait
```

Rows whose image is missing from the bucket fail to load, and files without a row do no harm, so back the bucket up at
about the same time.

Read the release notes and back up before an upgrade. Migrations only go forward, so an older image may not work with a
newer database.
