# Contributing to Caxadia

Bug reports, fixes, documentation and features are all welcome. By participating you agree to the
[Code of Conduct](CODE_OF_CONDUCT.md). Report security problems as [SECURITY.md](SECURITY.md) says, never in an
issue. For a larger change, open an issue before you build it. [CLAUDE.md](CLAUDE.md) has the layout and the rules.

## Development setup

You need the .NET 10 SDK, Node.js 22.22.3+ and Docker with Compose v2.

The shared `@jagveer/*` and `Jagveer.Platform.*` packages come from a private registry until they are published. Run
`python3 -I cloudbuild/packages.py` in a fresh checkout and again when its npm login has expired (an hour). The top of
the script lists the settings it needs. To build the images with Compose, also set `NPMRC="$HOME/.npmrc"`.

Start PostgreSQL and a stand-in for Accounts, then the API and the web app in two more terminals:

```bash
(cd spa/caxadia && npm ci)                    # the stand-in is in one of its packages
docker compose -f compose.yaml -f test/e2e/compose.e2e.yaml up -d --wait postgres accounts
ASPNETCORE_ENVIRONMENT=Development dotnet run --project backend/Caxadia.Api --no-launch-profile --urls http://127.0.0.1:5085
cd spa/caxadia && npm start                   # web app on http://localhost:4205
```

**Sign in** makes a new person with a Personal workspace and a Team, and every feature.

## Checks

| Task | Command |
|---|---|
| Backend and web app | `./test.sh` |
| Database tests too | `CAXADIA_TEST_POSTGRES="Host=localhost;Port=5437;Database=caxadia;Username=caxadia;Password=caxadia" ./test.sh` |
| Bucket tests too | `CAXADIA_TEST_S3="ServiceUrl=...;AccessKeyId=...;SecretAccessKey=..."` for a disposable store |
| Add a migration | `backend/scripts/add-migration.sh <Name>` |
| Whole stack, and the offline browser checks | [test/e2e/README.md](test/e2e/README.md) |
| Chart | `helm lint --strict` with `charts/caxadia/ci/base.yaml` and each `*-values.yaml` there, then `charts/caxadia/ci/template-assertions.sh` |
| Shell scripts | `git ls-files '*.sh' \| xargs shellcheck -x` |
| Secrets | `gitleaks git --config .gitleaks.toml .` |

Add or update tests for behaviour you change, and the guide in `docs/` that describes it. A new setting needs a validated
option with a working default, an entry in `docs/configuration.md` and, for Helm, `values.yaml`, `values.schema.json` and
a check in `ci/template-assertions.sh`.
[Conventional Commits](https://www.conventionalcommits.org/) are encouraged.

Something that another app needs too belongs in the shared packages. Files that say they are a copy, such as
`cloudbuild/lib.sh` and `docs/shared-settings.md`, come from the shared packages' repository, with the versions of the images
and of the .NET libraries. Change them there.

## CI and releases

Google Cloud Build runs `cloudbuild/ci.yaml` (every check above and the images) and `cloudbuild/publish.yaml`
(`sha-<commit>` images) on each push to `main`. There are no pull-request builds. The triggers pass the registry, the
reports bucket and the source connection; the configs never name them.

A release is a tag `vX.Y.Z` on a commit of `main` whose CI passed, with a `## X.Y.Z` section in
[CHANGELOG.md](CHANGELOG.md), which is its release note. `cloudbuild/release.yaml` then publishes both images and the
Helm chart at that version. Maintainers create the tag with their Cloud Build tagger.

## License

By contributing, you agree that your contributions are licensed under the [AGPL-3.0](LICENSE), the license of this
project.
