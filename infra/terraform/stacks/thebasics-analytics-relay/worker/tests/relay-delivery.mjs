import assert from "node:assert/strict";
import test from "node:test";

import worker, { CONTRACT_REVISION, validatePayload } from "../analytics-relay.mjs";
import { readProducer } from "./producer-source.mjs";
import {
  assertAccepted,
  captureRelay,
  commandEvent,
  failureEvent,
  featureEvent,
  payloadForEvent,
  playerPseudonym,
  postBatch,
  runtimeBaseProperties,
  runtimeEnvelope,
  serverInstallId,
} from "./relay-fixtures.mjs";

export function registerDeliveryTests() {
  test("health exposes the relay contract required by the mod", async () => {
    const source = readProducer("ModSystems/Analytics/RelayAnalyticsSink.cs");
    const requiredRevision = source.match(
      /RequiredRelayContractRevision\s*=\s*(\d+)/,
    );

    assert.ok(requiredRevision, "missing RequiredRelayContractRevision");
    assert.ok(CONTRACT_REVISION >= Number(requiredRevision[1]), "relay must support the current mod contract");
    assert.match(source, /\["online_player_count"\]\s*=\s*Math\.Clamp\(GetOnlinePlayerCount\(\), 0, MaxOnlinePlayerCount\)/);
    assert.doesNotMatch(source, /\["online_player_count_bucket"\]/);

    const response = await worker.fetch(
      new Request("https://relay.example/health"),
      {},
    );
    const health = await response.json();

    assert.equal(health.ok, true);
    assert.equal(health.contract_revision, CONTRACT_REVISION);
  });

  test("relay forwards every event family and registered semantic labels", async () => {
    const { lastLog, upstreamBody, upstreamCalls } = captureRelay();

    const common = runtimeBaseProperties();
    const timestamp = new Date().toISOString();
    const events = [
      {
        name: "analytics consent changed",
        properties: {
          ...common,
          previous_consent_level: "server",
          new_consent_level: "personalized",
          personalized_analytics_requested: true,
        },
        timestamp,
      },
      {
        name: "mod failure",
        properties: {
          ...common,
          area: "analytics",
          operation: "startup_sentinel",
          severity: "warning",
          result: "update_failed",
          success: false,
          recovered: true,
          exception_type: "InvalidOperationException",
        },
        timestamp,
      },
      commandEvent("sethome"),
      {
        name: "config snapshot",
        properties: {
          ...common,
          enable_global_ooc: true,
          typing_indicator_display_mode: "Both",
          language_count_bucket: "1-5",
          home_warmup_seconds_bucket: "1-5",
          register_home_commands: true,
        },
        timestamp,
      },
      featureEvent("home-spawn", "set_home"),
      {
        name: "player session ended",
        properties: {
          ...common,
          pseudonymous_player_id: playerPseudonym,
          session_duration_bucket: "30-120m",
          session_end_reason: "disconnect",
        },
        timestamp,
      },
      {
        name: "player session started",
        properties: {
          ...common,
          pseudonymous_player_id: playerPseudonym,
        },
        timestamp,
      },
      {
        name: "server started",
        properties: {
          ...common,
          remote_feature_flags_allowed: false,
          error_telemetry_allowed: true,
          performance_telemetry_allowed: false,
          personalized_analytics_requested: true,
        },
        timestamp,
      },
      {
        name: "server stopped",
        properties: common,
        timestamp,
      },
    ];

    const response = await postBatch(runtimeEnvelope(events));

    assert.equal(response.status, 204);
    assert.equal(upstreamCalls.length, 1);
    const forwarded = upstreamBody();
    assert.deepEqual(forwarded.batch.map((event) => event.event), events.map((event) => event.name));
    for (const event of forwarded.batch) {
      assert.equal(event.properties.distinct_id, serverInstallId);
      assert.equal(event.properties.online_player_count, 0);
      assert.equal(event.properties.$geoip_disable, true);
      assert.equal(event.properties.$process_person_profile, false);
    }

    const log = lastLog();
    assert.equal(log.outcome, "accepted");
    assert.equal(log.accepted_event_count, events.length);
    assert.equal(log.rejected_event_count, 0);
    assert.equal(log.forwarded_event_count, events.length);
    assert.equal(log.upstream_status, 200);
  });

  test("relay rejects identifying label-shaped values and unknown properties without logging them", async () => {
    const { logLines, upstreamCalls } = captureRelay();

    const response = await postBatch(runtimeEnvelope([
      featureEvent("proximity_chat", "alice"),
      featureEvent("alice", "send_normal"),
      commandEvent("123456789"),
      failureEvent({ area: "alice" }),
      failureEvent({ operation: "alice" }),
      failureEvent({ severity: "alice" }),
      failureEvent({ result: "alice" }),
      featureEvent("proximity_chat", "send_normal", { chat_text: "private message content" }),
      featureEvent("proximity_chat", "send_normal", { $geoip_disable: false }),
      featureEvent("proximity_chat", "send_normal", { $process_person_profile: true }),
    ]));

    assert.equal(response.status, 400);
    assert.equal(upstreamCalls.length, 0);
    const body = await response.json();
    assert.equal(body.error, "no_valid_events");
    assert.equal(body.rejected_event_count, 10);
    assert.deepEqual(body.rejection_reasons, { invalid_string_value: 7, unknown_property: 3 });
    assert.doesNotMatch(logLines.join("\n"), /alice|123456789|private message content/);
    assert.doesNotMatch(logLines.join("\n"), new RegExp(serverInstallId));
  });

  test("relay rejects personalized properties without personalized consent", async () => {
    const { lastLog, upstreamCalls } = captureRelay();

    const event = {
      name: "player session started",
      properties: {
        ...runtimeBaseProperties("server"),
        pseudonymous_player_id: playerPseudonym,
      },
      timestamp: new Date().toISOString(),
    };
    const response = await postBatch(runtimeEnvelope([event], "server"));

    assert.equal(response.status, 400);
    assert.equal(upstreamCalls.length, 0);
    assert.deepEqual(lastLog().rejection_reasons, { personalized_property_without_consent: 1 });
  });

  test("relay accepts actor attribution on player-initiated event families", () => {
    const events = [
      commandEvent("sethome", { pseudonymous_player_id: playerPseudonym }),
      featureEvent("home-spawn", "set_home", { pseudonymous_player_id: playerPseudonym }),
      failureEvent({ pseudonymous_player_id: playerPseudonym }),
    ];

    const validation = validatePayload(runtimeEnvelope(events));

    assertAccepted(validation, "player actor attribution");
    for (const event of validation.events) {
      assert.equal(event.properties.pseudonymous_player_id, playerPseudonym);
    }
  });

  test("relay rejects malformed actor attribution", () => {
    const validation = validatePayload(payloadForEvent("command used", {
      command_name: "sethome",
      pseudonymous_player_id: "raw-player-uid",
      result: "success",
      success: true,
    }));

    assert.equal(validation.ok, true);
    assert.equal(validation.events.length, 0);
    assert.deepEqual(validation.rejected, ["invalid_pseudonymous_player_id"]);
  });

  test("relay forwards valid events from a mixed batch and reports partial acceptance", async () => {
    const { lastLog, logLines, upstreamBody, upstreamCalls } = captureRelay();

    const response = await postBatch(runtimeEnvelope([
      featureEvent("home-spawn", "set_home"),
      featureEvent("proximity_chat", "send_normal", { player_name: "must not pass" }),
    ]));

    assert.equal(response.status, 202);
    assert.deepEqual(await response.json(), {
      ok: true,
      accepted_event_count: 1,
      rejected_event_count: 1,
      rejection_reasons: { unknown_property: 1 },
    });
    assert.equal(upstreamCalls.length, 1);
    assert.equal(upstreamBody().batch.length, 1);
    assert.equal(upstreamBody().batch[0].properties.feature_name, "home-spawn");

    const log = lastLog();
    assert.equal(log.outcome, "partially_accepted");
    assert.equal(log.accepted_event_count, 1);
    assert.equal(log.rejected_event_count, 1);
    assert.deepEqual(log.rejection_reasons, { unknown_property: 1 });
    assert.doesNotMatch(logLines.join("\n"), /must not pass/);
  });

  test("relay preserves request-level consent and batch-size limits", async () => {
    const { upstreamCalls } = captureRelay();

    const invalidConsent = await postBatch(runtimeEnvelope([
      featureEvent("proximity_chat", "send_normal"),
    ], "disabled"));
    assert.equal(invalidConsent.status, 400);
    assert.deepEqual(await invalidConsent.json(), { error: "invalid_consent_level" });

    const oversized = await postBatch(runtimeEnvelope(
      Array.from({ length: 51 }, () => featureEvent("proximity_chat", "send_normal")),
    ));
    assert.equal(oversized.status, 400);
    assert.deepEqual(await oversized.json(), { error: "invalid_event_count" });
    assert.equal(upstreamCalls.length, 0);
  });

  test("relay reports PostHog rejection without exposing the upstream body", async () => {
    const { lastLog } = captureRelay({ status: 500 });

    const response = await postBatch(runtimeEnvelope([
      featureEvent("proximity_chat", "send_normal", { chat_type: "normal" }),
    ]));

    assert.equal(response.status, 502);
    assert.deepEqual(await response.json(), { error: "upstream_rejected" });
    assert.equal(lastLog().outcome, "upstream_failed");
    assert.equal(lastLog().upstream_status, 500);
    assert.equal(lastLog().forwarded_event_count, 1);
  });

  test("relay reports PostHog connection failure without logging exception text", async () => {
    const { lastLog, logLines } = captureRelay({
      requestError: new TypeError("connection failed with private details"),
    });

    const response = await postBatch(runtimeEnvelope([
      featureEvent("proximity_chat", "send_normal", { chat_type: "normal" }),
    ]));

    assert.equal(response.status, 502);
    assert.deepEqual(await response.json(), { error: "upstream_failed" });
    assert.equal(lastLog().outcome, "upstream_failed");
    assert.equal(lastLog().request_error, "upstream_failed");
    assert.equal(lastLog().upstream_status, null);
    assert.doesNotMatch(logLines.join("\n"), /connection failed|private details/);
  });
}
