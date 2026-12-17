# The BASICs Analytics Relay

This stack deploys the BASIC-owned intake endpoint used by The BASICs server-install analytics.

## Contract

- Endpoint: `https://thebasics-analytics-relay.basic-bit-1001.workers.dev/v1/events/batch`
- Client: The BASICs mod server process only, after root-admin opt-in.
- Accepted event schema: allowlisted event names and per-event property keys in [the contract](worker/analytics-contract.mjs), with bounded [values](worker/analytics-values.mjs).
- Forwarding target: PostHog `/batch/` with `$process_person_profile=false` and `$geoip_disable=true`.

The Worker rejects unknown event names, unknown properties, oversized batches, and malformed server install IDs. It does not accept chat text, command arguments, player names, raw player IDs, IPs, world names, seeds, coordinates, or raw config. With personalized consent, player-initiated command, feature, failure, and session events may include a per-server HMAC pseudonym. This remains an event property: PostHog person profiles stay disabled and the server install remains the event identity.

Current producers send the exact bounded `online_player_count` as a server-level numeric metric so PostHog can normalize activity by concurrent population. The relay continues to accept the legacy `online_player_count_bucket` property from already-released mod versions.

Contract revision 7 adds Scene Marker action counts and `enable_scene_markers` config snapshots. Scene events remain installation-only even under personalized consent. The relay rejects pseudonyms and any fields outside the specific scene action's bounded property set. Reader opens and bubble impressions are client observations validated by the game server. They do not prove that a player read the text. See [Scene Marker metric definitions](../../../../docs/analytics/scene-markers.md).

Contract revision 8 accepts `scene_mount=ceiling` for placed and moved Scene Marker events, alongside `ground` and `wall`. Deploy the revision 8 relay before publishing a mod that requires it.

Contract revision 9 adds `setup wizard journey`: server-issued run IDs, bounded sequence numbers, finite page/action/choice/result labels, and pending-restart status. Existing server consent reports anonymous runs; personalized consent may add the existing per-server actor pseudonym. Numeric and text edits report only `edited`. Analyze ordered runs by `wizard_run_id`, since the server install remains `distinct_id`. A missing final event does not prove abandonment, and saved pending-restart configuration does not prove activation. Deploy revision 9 before publishing a mod that requires it.

Closed values and semantic analytics labels use explicit server-side registries. This includes `feature_name`, `action`, `command_name`, `result`, `area`, `operation`, and `severity`, because string shape alone cannot distinguish a legitimate label from a player name or identifier. The contract suite derives literals from known C# analytics seams, covers dynamic labels with explicit fixtures, and fails CI when a producer emits a value that the relay does not recognize. This keeps the registries synchronized without weakening the privacy boundary.

Revision 12 separates the HTTP entry point, [batch validation](worker/analytics-validation.mjs), event contract and value checks. The accepted payloads and minimum revision required by the mod stay the same. [Terraform](main.tf) packages only the paths in [the module manifest](worker/modules.json). Keep that list sorted and relative to `worker/`. Use static imports in the Worker so the full set of dependencies is known at startup. The package test compares that set with the manifest and exercises a health check and a synthetic batch. Its source check flags dynamic import syntax and comments immediately after the import keyword, even on paths the requests never reach. Use the `.test.mjs` suffix for tests and put helpers in `worker/tests/`. Keep both out of runtime imports.

Pull requests that change the manifest or any Worker runtime module must also increase `CONTRACT_REVISION` in `worker/analytics-relay.mjs`. Release builds independently verify that the deployed relay revision satisfies the mod's `RequiredRelayContractRevision` before publishing.

## Batch behavior

- Fully valid batches are forwarded and return `204 No Content`.
- Mixed batches forward valid events, drop invalid events, and return `202 Accepted` with aggregate accepted/rejected counts and rejection reasons.
- Batches with no valid events return `400 Bad Request` and are not forwarded.
- PostHog connection failures and upstream rejections return `502 Bad Gateway`.

Every handled batch produces one structured Worker log with aggregate counts, rejection reasons, upstream status, and processing duration. Logs never include request bodies, event properties, server install IDs, player pseudonyms, or IP addresses.

The relay owns both PostHog control properties. Clients cannot submit or override them. Disabling GeoIP prevents PostHog from treating the Cloudflare Worker egress location as server geography.

## Operational monitoring

Terraform keeps custom Workers Logs enabled, persisted, and sampled at 100% for this low-volume relay. Automatic invocation logs stay disabled so request metadata is not retained with the sanitized batch summaries. In Cloudflare, open **Workers & Pages**, select `thebasics-analytics-relay`, then open **Observability**. Query custom logs containing `analytics_batch_processed` and monitor:

- `outcome = upstream_failed` or an `upstream_status` of 500 or greater;
- non-zero `rejected_event_count`, grouped by the bounded `rejection_reasons` values;
- sudden changes in `accepted_event_count` and `duration_ms`.

PostHog cannot reveal rejected batches or upstream delivery failures because those events never arrive there. Treat Workers Logs as the delivery-health source and the PostHog telemetry-volume insight as the accepted-event source.

From the repository root, run the contract and package tests together on Node.js 22.15 or newer.

```powershell
$worker = "infra/terraform/stacks/thebasics-analytics-relay/worker"
node --test "$worker/analytics-relay.test.mjs" "$worker/tests/package.test.mjs"
```

## Deploy

1. Bootstrap the encrypted S3 backend from `infra/terraform/bootstrap/thebasics-analytics-state` if it does not already exist.
2. Copy `backend.hcl.example` to `backend.hcl` and fill in the S3 bucket and KMS key ARN from bootstrap outputs.
3. Copy `terraform.tfvars.example` to `terraform.tfvars` and fill in the Cloudflare account ID and PostHog project token.
4. Export `CLOUDFLARE_API_TOKEN` with permissions to manage Workers for the account.
5. Run `terraform init -backend-config=backend.hcl`, then `terraform plan`, then `terraform apply`.

`terraform.tfvars` and `backend.hcl` are intentionally ignored because the stack state and secret bindings are sensitive.

## CI/CD Deploy

Use the `Terraform Infra` workflow from GitHub Actions after the bootstrap backend exists.

Required production environment secrets are documented in `infra/README.md`. The workflow:

- validates Terraform formatting, Terraform configuration, and Worker JavaScript syntax on PRs and pushes;
- runs manual relay plans with `workflow_dispatch` action `plan`;
- runs manual relay applies with `workflow_dispatch` action `apply`, guarded to `main` and the `production` environment.
