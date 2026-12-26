# Caxadia Helm chart

Runs the Caxadia API with its MCP endpoint and background jobs, the web app and, to try it out, PostgreSQL.
[Self-hosting](../../docs/self-hosting.md) says what to prepare and shows a values file to start from. Every value is
explained in [values.yaml](values.yaml), and [Configuration](../../docs/configuration.md) lists the settings behind them.

Worth knowing:

- The chart refuses to render without `global.imageRegistry`, the addresses of Accounts (`config.accounts`) and the Secret
  with its service client.
- The migration Job runs before an install or upgrade, with its own ServiceAccount and only the database settings. With
  `serviceAccount.create=false`, create both accounts yourself. Secrets that you name must exist before it runs.
- With `networkPolicy.enabled`, the API may reach DNS and the bundled database. Add Accounts, its identity provider, the
  bucket and the Chat provider to `networkPolicy.extraEgress`, and your ingress to `networkPolicy.ingressFrom`. For Google
  credentials on GKE that includes the metadata server:

  ```yaml
  networkPolicy:
    extraEgress:
      - to: [{ ipBlock: { cidr: 169.254.169.254/32 } }]
        ports: [{ protocol: TCP, port: 80 }]
  ```

  `networkPolicy.allowExternalEgress` lets the API reach the public internet. The cards of pages that posts link to,
  notifications on devices, teams' channels, agents that are called on a server of their own and the feeds that agents
  follow all need it.

- Chat needs a gateway timeout of at least 120 seconds. After the wait of `backend.shutdownDelaySeconds`, a stopping pod has 140
  seconds to finish its answers: `backend.terminationGracePeriodSeconds` covers both.
- `config.extraAppSettings` sets anything without a value of its own. It refuses what has one.

After a change, run the checks:

```bash
for values in charts/caxadia/ci/*-values.yaml; do helm lint charts/caxadia --strict -f charts/caxadia/ci/base.yaml -f "$values"; done
charts/caxadia/ci/template-assertions.sh
```
