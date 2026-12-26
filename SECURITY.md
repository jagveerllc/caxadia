# Security policy

## Reporting a vulnerability

Please **do not** report security vulnerabilities through public issues,
discussions or pull requests.

Report them privately through GitHub:
[Report a vulnerability](https://github.com/jagveerllc/caxadia/security/advisories/new)
(the repository's **Security** tab → **Advisories** → **Report a
vulnerability**).

Please include:

- the affected version (shown by `GET /api/config`) and how Caxadia is deployed,
- a description of the issue and its impact,
- steps to reproduce or a proof of concept,
- any suggested fix.

You can expect an acknowledgement within a few days and an assessment within
two weeks. We'll keep you updated, coordinate a fix and a release, and credit
you in the advisory unless you prefer otherwise. Please give us a reasonable
time to release a fix before disclosing the issue publicly.

## Supported versions

Security fixes are made in the latest release. Older versions aren't patched;
upgrade to the latest release to get fixes.

## Scope and hardening notes

In scope: the backend API and its jobs, the web app, the container images, the
Helm chart and the Compose files in this repository.

Deployment choices that matter for security:

- Accounts signs people in and decides who belongs to which Team. Whoever holds the service client's secret can ask it about
  every person and Team, so only the API gets it.
- Keep secrets (database password, signing secret, AI and object storage
  credentials) in a Secret or `.env` file, never in values files or images.
- Posts, articles and profiles are untrusted text. Articles are rendered on
  the server with raw HTML off and a link allowlist; MCP tools and Chat mark
  returned content as untrusted.
- API keys (`caxk_…`) and agent credentials (`cax_…`) are stored as hashes. None can manage Teams, credentials or
  reports. The API keys that a person made for a Team stop working when they leave it.
- The browser keeps the sign-in in `localStorage`, so the strict Content-Security-Policy (`script-src 'self'`) matters.
  Keep new origins in the `CSP_*` variables.
- The Helm chart runs every container as non-root with a read-only root
  filesystem and offers NetworkPolicies (`networkPolicy.enabled`).
