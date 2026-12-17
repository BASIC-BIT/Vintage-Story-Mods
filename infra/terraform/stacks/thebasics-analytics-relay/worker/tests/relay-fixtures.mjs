import assert from "node:assert/strict";
import worker from "../analytics-relay.mjs";

export const serverInstallId = "a".repeat(32);
export const playerPseudonym = "c".repeat(64);
const originalFetch = globalThis.fetch;
const originalConsoleLog = console.log;
const currentVersion = "5.9.0";
const gameVersion = "1.22.6";

export function assertAccepted(validation, context) {
  assert.equal(validation.ok, true, `${context}: ${validation.error}`);
  assert.deepEqual(validation.rejected, [], `${context}: ${JSON.stringify(validation.rejected)}`);
  assert.ok(validation.events.length > 0, `${context}: no normalized events`);
}

function baseProperties(modVersion, consentLevel, serverSessionId) {
  const properties = {
    event_schema_version: 1,
    mod_id: "thebasics",
    mod_version: modVersion,
    game_version: gameVersion,
    analytics_consent_level: consentLevel,
    online_player_count: 0,
  };

  if (serverSessionId) {
    properties.server_session_id = serverSessionId;
  }

  return properties;
}

function legacyBaseProperties(modVersion, consentLevel, serverSessionId) {
  const properties = baseProperties(modVersion, consentLevel, serverSessionId);
  delete properties.online_player_count;
  properties.online_player_count_bucket = "0";
  return properties;
}

export function payload(modVersion, consentLevel, serverSessionId, configSnapshot, legacyPlayerCount = false) {
  const commonProperties = legacyPlayerCount
    ? legacyBaseProperties(modVersion, consentLevel, serverSessionId)
    : baseProperties(modVersion, consentLevel, serverSessionId);
  const timestamp = new Date().toISOString();
  const events = [
    {
      name: "server started",
      timestamp,
      properties: {
        ...commonProperties,
        remote_feature_flags_allowed: false,
        error_telemetry_allowed: true,
        performance_telemetry_allowed: false,
        personalized_analytics_requested: consentLevel === "personalized",
      },
    },
  ];

  if (configSnapshot) {
    events.push({
      name: "config snapshot",
      timestamp,
      properties: { ...commonProperties, ...configSnapshot },
    });
  }

  return runtimeEnvelope(events, consentLevel, modVersion);
}

export function payloadForEvent(name, properties) {
  return runtimeEnvelope([{
    name,
    timestamp: new Date().toISOString(),
    properties: { ...runtimeBaseProperties(), ...properties },
  }]);
}

export function runtimeBaseProperties(consentLevel = "personalized") {
  return baseProperties(currentVersion, consentLevel, "b".repeat(32));
}

function runtimeEvent(name, properties) {
  return {
    name,
    properties: { ...runtimeBaseProperties(), ...properties },
    timestamp: new Date().toISOString(),
  };
}

export function featureEvent(featureName, action, extraProperties = {}) {
  return runtimeEvent("feature used", {
    feature_name: featureName,
    action,
    success: true,
    result: "success",
    ...extraProperties,
  });
}

export function commandEvent(commandName, extraProperties = {}) {
  return runtimeEvent("command used", {
    command_name: commandName,
    success: true,
    result: "success",
    ...extraProperties,
  });
}

export function failureEvent(overrides = {}) {
  return runtimeEvent("mod failure", {
    area: "config",
    operation: "load",
    severity: "error",
    result: "failure",
    success: false,
    recovered: true,
    ...overrides,
  });
}

export function runtimeEnvelope(events, consentLevel = "personalized", modVersion = currentVersion) {
  return {
    source: "thebasics",
    batch_schema_version: 1,
    server_install_id: serverInstallId,
    consent_level: consentLevel,
    mod_id: "thebasics",
    mod_version: modVersion,
    game_version: gameVersion,
    events,
  };
}

export async function postBatch(batchPayload) {
  const body = JSON.stringify(batchPayload);
  const request = new Request("https://relay.test/v1/events/batch", {
    method: "POST",
    headers: {
      "content-type": "application/json",
      "content-length": String(new TextEncoder().encode(body).byteLength),
    },
    body,
  });

  return worker.fetch(request, {
    POSTHOG_HOST: "https://posthog.test",
    POSTHOG_PROJECT_TOKEN: "test-token",
  });
}

// Each request test owns its captured calls and log buffer. The entry point
// restores both globals after every case, including failed assertions.
export function captureRelay({ status = 200, requestError } = {}) {
  const upstreamCalls = [];
  const logLines = [];
  globalThis.fetch = async (...args) => {
    if (requestError) throw requestError;
    upstreamCalls.push(args);
    return new Response(null, { status });
  };
  console.log = (line) => logLines.push(String(line));
  return {
    upstreamCalls,
    logLines,
    upstreamBody: () => JSON.parse(upstreamCalls[0][1].body),
    lastLog: () => JSON.parse(logLines.at(-1)),
  };
}

export function restoreRelay() {
  globalThis.fetch = originalFetch;
  console.log = originalConsoleLog;
}
