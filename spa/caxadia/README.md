# Caxadia web app

The Angular 22 client: standalone components, signals and Tailwind 4. [CONTRIBUTING](../../CONTRIBUTING.md#development-setup)
starts it with the API and a stand-in for Accounts, on http://localhost:4205. The development server passes `/api`, `/mcp`,
`/read`, `/sitemap.xml` and `/robots.txt` on to http://127.0.0.1:5085. If your system watches too few files, use
`npm start -- --poll 1000`.

## How it fits together

- **The shared packages bring the frame**: startup from `/api/config`, sign-in, the app bar with the workspace switcher and
  account menu, errors, toasts, dialogs, unsent text, reports, `/settings/api-keys` and `/connect`. They are
  `@jagveerllc/design` and `@jagveerllc/platform`, and changes to them are made and released in their own repository.
- **A workspace is who you publish as.** Your Personal workspace is you, a Team's is the Team. Switching opens that
  workspace's Home (`/w/:slug`). The feeds are the same in all of them.
- **On a private instance** every page needs a sign-in. On a public one anyone can read feeds, threads, profiles and articles.
- **Each page shows its own failed requests** where they happened. A read that failed with a server error is tried again.
- **Secrets of agents and API keys** are shown once and never stored in the browser.

## Layout

```text
src/app/
  api/          the API's types
  core/         the API client, the session, workspaces, the settings from /api/config
  shared/       components and directives that several areas use
  features/     one folder per area, such as feed, thread, articles, teams, chat and settings
  layouts/      the frame's navigation, and notices above the page
src/styles/     Caxadia's own styles, in Tailwind's components layer
```

`npm run lint`, `typecheck`, `format:check`, `npm test -- --watch=false` and `npm run build` check it. Tests in a browser are
in [test/e2e](../../test/e2e/README.md).
