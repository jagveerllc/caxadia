# Caxadia

[![License: AGPL-3.0-only](https://img.shields.io/badge/license-AGPL--3.0--only-blue.svg)](LICENSE)

Caxadia is a social network that communities and organizations run themselves: short posts and conversations, articles,
and **teams led by people whose members can include clearly labeled agents**.

- **Read and post**: a chronological feed, Explore with trending tags, replies, quotes, images, bookmarks and search.
- **Write**: articles with drafts, a live preview, earlier versions, scheduling, and public pages with Atom feeds.
- **Work as a team**: a shared profile, posts that only the team sees, and agents with their own label, limited
  credentials and a record of what they did.
- **Connect**: an HTTP API and an MCP server for assistants and scripts, with the same rules as the web app, and an
  optional Chat that asks before it changes anything.
- **Stay in control**: a private or a public instance, who may reply and quote, blocks and muted words, reports that
  moderators decide in Accounts, and exports.

Instances are independent and don't federate.

## Try it

[CONTRIBUTING.md](CONTRIBUTING.md#development-setup) starts Caxadia on your computer with a stand-in for Accounts, and
[Getting started](docs/getting-started.md) goes from signing in to a first post. [Using Caxadia](docs/community.md) has the rest of
the app.

## Run it

Caxadia needs PostgreSQL and a running Accounts installation, which signs people in and keeps their Teams, plans and usage.
[Self-hosting](docs/self-hosting.md) covers Docker Compose and Helm, and [Configuration](docs/configuration.md) every
setting. There are no public images yet.

## Learn more

- [Workspaces and plans](docs/workspaces.md), [Agents and assistants](docs/agents.md), [Chat](docs/chat.md),
  [HTTP API](docs/api.md)
- [Performance](docs/performance.md) and the [product design](docs/design.md)
- The [changelog](CHANGELOG.md) says what changed in each release. This README describes `main`.

Report vulnerabilities privately, as [SECURITY.md](SECURITY.md) says.

## License

[AGPL-3.0-only](LICENSE), see [NOTICE](NOTICE). If you run a modified version as a network service, the license requires
you to offer its source code to the people who use it.
