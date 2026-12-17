import assert from "node:assert/strict";
import test from "node:test";

import { validatePayload } from "../analytics-relay.mjs";
import { assertAccepted, payloadForEvent, playerPseudonym, serverInstallId } from "./relay-fixtures.mjs";

export const sceneActions = ["placed", "saved", "reader_opened", "marked_read", "marked_unread", "moved", "removed", "bubble_viewed"];

export function sceneProperties(action) {
  const properties = {
    feature_name: "scene_markers", action, success: true, result: "success",
    scene_display_mode: "when_targeted", scene_content: "written",
    scene_locked: false, scene_body_shown: true,
  };
  if (action === "placed" || action === "moved") {
    properties.scene_placement = action === "placed" ? "fresh" : "reused";
    properties.scene_mount = "ground";
  }
  if (action === "saved") properties.scene_save_kind = "first_content";
  if (action === "reader_opened") properties.scene_read_source = "placed";
  return properties;
}

export function registerSceneTests() {
  test("accepts every scene marker action under both consent levels", () => {
    for (const action of sceneActions) {
      for (const consent of ["server", "personalized"]) {
        const batch = payloadForEvent("feature used", sceneProperties(action));
        batch.consent_level = consent;
        batch.events[0].properties.analytics_consent_level = consent;
        const result = validatePayload(batch);
        assertAccepted(result, `${action}/${consent}`);
        const actual = result.events[0].properties;
        for (const [key, value] of Object.entries(sceneProperties(action))) assert.equal(actual[key], value);
        assert.equal(actual.distinct_id, serverInstallId);
        assert.equal(actual.pseudonymous_player_id, undefined);
      }
    }
  });

  test("accepts all bounded scene property values", () => {
    for (const [action, key, values] of [
      ["saved", "scene_display_mode", ["when_targeted", "always_nearby", "on_interaction"]],
      ["saved", "scene_content", ["empty", "written"]],
      ["saved", "scene_locked", [true, false]],
      ["saved", "scene_body_shown", [true, false]],
      ["placed", "scene_placement", ["fresh", "reused"]],
      ["placed", "scene_mount", ["ground", "wall", "ceiling"]],
      ["moved", "scene_mount", ["ground", "wall", "ceiling"]],
      ["saved", "scene_save_kind", ["empty", "first_content", "edit"]],
      ["reader_opened", "scene_read_source", ["placed", "held"]],
    ]) {
      for (const value of values) assertAccepted(validatePayload(payloadForEvent("feature used", {
        ...sceneProperties(action), [key]: value,
      })), `${key}=${value}`);
    }
  });

  test("rejects private, unbounded and misplaced scene data", () => {
    for (const addition of [
      { scene_title: "private title" }, { scene_body: "private body" }, { scene_position: "1,2,3" },
      { scene_marker_id: "private-id" }, { pseudonymous_player_id: playerPseudonym },
      { scene_display_mode: "private title" }, { scene_locked: "false" },
      { scene_content: "some text" }, { scene_save_kind: "unknown" },
      { scene_read_source: "placed" }, { action: "send" }, { chat_type: "normal" },
    ]) {
      const result = validatePayload(payloadForEvent("feature used", { ...sceneProperties("saved"), ...addition }));
      assert.equal(result.events.length, 0, JSON.stringify(addition));
      assert.equal(result.rejected.length, 1, JSON.stringify(addition));
    }
    const wrongFeature = validatePayload(payloadForEvent("feature used", {
      feature_name: "tpa", action: "request", scene_content: "written",
    }));
    assert.equal(wrongFeature.events.length, 0);
  });

  test("accepts scene enablement only as a boolean config snapshot", () => {
    assertAccepted(validatePayload(payloadForEvent("config snapshot", { enable_scene_markers: true })), "scene config");
    for (const [name, value] of [["config snapshot", "true"], ["feature used", true]]) {
      const result = validatePayload(payloadForEvent(name, { enable_scene_markers: value }));
      assert.equal(result.events.length, 0);
    }
  });
}

export function registerDiceTests() {
  test("dice telemetry accepts bounded adoption data and canonical command outcomes", () => {
    for (const command_name of ["roll", "proll"]) {
      for (const result of ["success", "help", "disabled", "invalid_input", "rate_limited", "failure"]) {
        assertAccepted(validatePayload(payloadForEvent("command used", { command_name, success: result === "success", result })), command_name + result);
      }
    }
    assertAccepted(validatePayload(payloadForEvent("feature used", {
      feature_name: "dice", action: "send", success: true, result: "success",
      chat_type: "whisper", dice_complexity: "advanced", dice_explode: true,
      dice_reroll: true, dice_keep_drop: true, dice_success_pool: true,
      dice_arithmetic: false, dice_helpers: false
    })), "public dice adoption");
    for (const key of ["expression", "reason", "faces", "roll_result"]) {
      const checked = validatePayload(payloadForEvent("feature used", { feature_name: "dice", [key]: "private data" }));
      assert.ok(checked.rejected.includes("unknown_property"), key);
    }
    const arbitrary = validatePayload(payloadForEvent("feature used", { feature_name: "dice", dice_complexity: "secret reason" }));
    assert.ok(arbitrary.rejected.length > 0);
  });

  test("scene actions cannot be attributed to another feature", () => {
    for (const action of sceneActions) {
      const result = validatePayload(payloadForEvent("feature used", { feature_name: "dice", action }));
      assert.equal(result.events.length, 0, action);
      assert.equal(result.rejected.length, 1, action);
    }
  });
}
