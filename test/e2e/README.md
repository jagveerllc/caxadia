# End-to-end tests

Playwright drives the whole Compose stack (nginx, the API and PostgreSQL) in Chromium, with the shared packages' stand-in
for Accounts and its identity provider. The suite runs on a private and on a public instance. CI runs the private one
on every push to `main`.

From the repository root, with Docker and Node.js 22.22.3+ (22.x) or 24.15+ (24.x), and the shared packages' npm login
([CONTRIBUTING](../../CONTRIBUTING.md#development-setup)):

```bash
(cd spa/caxadia && npm ci)                    # the stand-in is in @jagveerllc/platform
test/e2e/run.sh private                       # or public; further arguments go to playwright test
E2E_KEEP=1 test/e2e/run.sh private            # keeps the stack, to run specs again:
cd test/e2e && E2E_VARIANT=private APP=http://localhost:17970 ACCOUNTS=http://localhost:17972 npx playwright test --project=private
```

`run.sh` builds and starts the project `caxadia-e2e-<variant>`, removing an earlier one with its data first, and removes
it at the end. If a step fails, the stack's logs are in `test-results/compose-<variant>.log`.

| Variable        | Default                         | Meaning                                                    |
| --------------- | ------------------------------- | ---------------------------------------------------------- |
| `E2E_PORT_BASE` | 17970 (private), 17975 (public) | The app. PostgreSQL is one higher, the stand-in two higher |
| `E2E_PROJECT`   | `caxadia-e2e-<variant>`         | The Compose project                                        |
| `E2E_KEEP`      | 0                               | 1 leaves the stack running                                 |

The variants differ in `Instance:Visibility`, and in `Media:RequireAltText` and `Media:SignedUrlMinutes`, so that both
values of each are covered.

## Offline browser checks

These run Chromium against the built web app with local API fixtures, without a stack: every page in both themes with axe,
stale addresses, failed saves, expired images and lost access. CI runs them on every push too.

```bash
(cd spa/caxadia && npm ci && npm run build)
(cd test/e2e && npm ci && npx playwright install chromium && npm run test:interactions)
```

## Writing a spec

- `lib/people.ts`: `people()` signs in alice, bob, carol, dave and mallory. `createTeam`,
  `createAgent`, `credential` and `revoke` do what they say, `introduce` publishes a team's first post, without which
  outsiders don't find the team, and `marker()` makes unique, searchable text.
- `lib/api.ts`: the API client. `lib/mcp.ts`: an MCP client on the official SDK. `lib/reports.ts`: `report`, and
  `decide`, a moderator's decision in Accounts.
- `lib/leaks.ts`: `expectNotFound` (the same answer as for an unknown id), `expectReadable`, `expectAbsent` and
  `feedSurfaces` (every feed and search as one text).
- `lib/fixtures.ts`: `test` with `as(user, path)` and `anonymous(path)`, which open the app signed in or not.

Make your own teams and posts, so that specs don't depend on each other. Show in each leak check that a member does see
what the outsider doesn't, so an empty page can't pass. Undo blocks, mutes and hidden profiles in `finally`. A new page or
dialog goes into the lists of `specs/a11y.spec.ts` and `interactions/theme.spec.ts`.
