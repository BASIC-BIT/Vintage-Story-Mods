import assert from "node:assert/strict";
import test from "node:test";

import { validatePayload } from "../analytics-relay.mjs";
import { sceneActions, sceneProperties } from "./feature-events.mjs";
import {
  addLiteralValues,
  currentConfigSnapshotProperties,
  currentProducerContracts,
  featureActionContracts,
  readProducer,
  readSources,
} from "./producer-source.mjs";
import { assertAccepted, payload, payloadForEvent, playerPseudonym } from "./relay-fixtures.mjs";

function chatPayload(onlinePlayerCount) {
  return payloadForEvent("feature used", {
    action: "send_normal",
    feature_name: "proximity_chat",
    online_player_count: onlinePlayerCount,
    result: "success",
    success: true,
  });
}

function failureContract(overrides) {
  return payloadForEvent("mod failure", {
    area: "config",
    operation: "load",
    severity: "error",
    result: "failure",
    recovered: true,
    success: false,
    ...overrides,
  });
}

export function registerProducerTests() {
  test("producer fixtures preserve feature associations for colliding actions", () => {
    const pairs = featureActionContracts([
      'AnalyticsService.TrackFeatureUsed("dice", "saved");',
      'AnalyticsService.TrackFeatureUsed(action: "removed", featureName: "tpa");',
      'SceneAnalytics.Track(data, "saved");',
    ]);
    assert.deepEqual(pairs, [
      { feature_name: "dice", action: "saved" },
      { feature_name: "tpa", action: "removed" },
      { feature_name: "scene_markers", action: "saved" },
    ]);
    for (const pair of pairs.slice(0, 2)) {
      assert.equal(validatePayload(payloadForEvent("feature used", pair)).events.length, 0);
    }
    assertAccepted(validatePayload(payloadForEvent("feature used", pairs[2])), "actual scene producer");
  });

  test("scene producer properties and dynamic observation actions have contract fixtures", () => {
    const source = readSources().filter((text) => text.includes("namespace thebasics.ModSystems.SceneDescriptions")).join("\n");
    const fixtureKeys = new Set(sceneActions.flatMap((action) => Object.keys(sceneProperties(action))));
    const keys = [...source.matchAll(/"(scene_[a-z_]+)"/g)].map((match) => match[1]).filter((key) => key !== "scene_markers");
    for (const key of keys) assert.ok(fixtureKeys.has(key), `Missing scene property contract fixture: ${key}`);
    const observer = readProducer("ModSystems/SceneDescriptions/SceneAnalyticsObserver.cs");
    const expression = observer.match(/var action = ([^;]+);/);
    assert.ok(expression, "missing scene observation action definition");
    const actions = new Set();
    addLiteralValues(actions, expression[1]);
    for (const action of actions) assert.ok(sceneActions.includes(action), `Missing observation action fixture: ${action}`);
  });

  test("relay accepts phase-one 5.6 and current 5.9 payloads", () => {
    const phaseOne = validatePayload(payload("5.6.0", "server", undefined, undefined, true));
    assertAccepted(phaseOne, "phase-one payload");

    const deployed = validatePayload(payload("5.9.0", "personalized", "b".repeat(32), undefined, true));
    assertAccepted(deployed, "deployed payload");

    const current = validatePayload(
      payload(
        "5.9.0",
        "personalized",
        "b".repeat(32),
        currentConfigSnapshotProperties(),
      ),
    );
    assertAccepted(current, "current payload");
  });

  test("producer discovery fails closed on unknown contract expressions", () => {
    assert.throws(
      () => addLiteralValues(new Set(), "BuildUnexpectedAnalyticsLabel()"),
      /Unsupported analytics contract expression/,
    );
  });

  test("relay accepts bounded exact online player counts and legacy buckets", () => {
    for (const onlinePlayerCount of [0, 1, 100, 10_000]) {
      const current = chatPayload(onlinePlayerCount);
      assertAccepted(validatePayload(current), `online_player_count=${onlinePlayerCount}`);
    }

    const legacy = chatPayload(0);
    delete legacy.events[0].properties.online_player_count;
    legacy.events[0].properties.online_player_count_bucket = "21-50";
    assertAccepted(validatePayload(legacy), "legacy online_player_count_bucket");

    for (const onlinePlayerCount of [-1, 10_001, 1.5, "5"]) {
      const invalidCount = chatPayload(onlinePlayerCount);
      assert.deepEqual(validatePayload(invalidCount).rejected, ["invalid_online_player_count"]);
    }
  });

  test("relay accepts current production event contracts", () => {
    const contracts = currentProducerContracts();
    const fixtures = {
      action: (value) => payloadForEvent("feature used", {
        action: value,
        feature_name: sceneActions.includes(value) ? "scene_markers" : "tpa",
        result: "success",
        success: true,
      }),
      area: (area) => failureContract({ area }),
      command_name: (value) => payloadForEvent("command used", {
        command_name: value,
        result: "success",
        success: true,
      }),
      feature_name: (value) => payloadForEvent("feature used", {
        action: value === "scene_markers" ? "saved" : "accept",
        feature_name: value,
        result: "success",
        success: true,
      }),
      operation: (operation) => failureContract({ operation }),
      result: (value) => payloadForEvent("command used", {
        command_name: "tpa",
        result: value,
        success: false,
      }),
      severity: (severity) => failureContract({ severity }),
    };

    const failures = [];
    for (const [field, values] of Object.entries(contracts)) {
      for (const value of values) {
        const result = validatePayload(fixtures[field](value));
        if (!result.ok || result.rejected.length > 0 || result.events.length === 0) {
          failures.push(`${field}=${value}: ${result.error ?? JSON.stringify(result.rejected)}`);
        }
      }
    }
    assert.deepEqual(failures, []);

    for (const pair of featureActionContracts(readSources())) {
      assertAccepted(validatePayload(payloadForEvent("feature used", pair)), `${pair.feature_name}:${pair.action}`);
    }

    const warmup = validatePayload(payloadForEvent("feature used", {
      action: "accept_warmup_start",
      feature_name: "tpa",
      result: "success",
      success: true,
      warmup_seconds_bucket: "1-5",
    }));
    assertAccepted(warmup, "warmup_seconds_bucket");
  });

  test("relay accepts bounded language-state reliability failures without language data", () => {
    for (const [operation, result, recovered] of [
      ["read_known_languages", "decode_failed", true],
      ["read_default_language", "decode_failed", true],
      ["join_reconcile", "default_language_unknown", false],
      ["join_reconcile", "default_language_repaired", true],
      ["character_restore", "default_language_unknown", false],
    ]) {
      const validation = validatePayload(payloadForEvent("mod failure", {
        area: "language_state",
        operation,
        severity: "warning",
        result,
        recovered,
        success: false,
        pseudonymous_player_id: playerPseudonym,
      }));

      assertAccepted(validation, `${operation}:${result}`);
      const properties = validation.events[0].properties;
      assert.equal(properties.pseudonymous_player_id, playerPseudonym);
      assert.equal(Object.hasOwn(properties, "language_name"), false);
      assert.equal(Object.hasOwn(properties, "exception_message"), false);
    }

    const privateLanguageData = validatePayload(payloadForEvent("mod failure", {
      area: "language_state",
      operation: "join_reconcile",
      severity: "warning",
      result: "default_language_unknown",
      recovered: false,
      success: false,
      language_name: "private-language-name",
    }));
    assert.deepEqual(privateLanguageData.rejected, ["unknown_property"]);
  });
}
