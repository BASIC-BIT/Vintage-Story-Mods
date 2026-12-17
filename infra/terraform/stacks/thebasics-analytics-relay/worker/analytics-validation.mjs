import { eventPropertiesError, isAllowedEvent, propertyError } from "./analytics-contract.mjs";
import { invalid, isVersionString, normalizePropertyValue } from "./analytics-values.mjs";

const MAX_EVENTS = 50;
const MAX_EVENT_AGE_MS = 7 * 24 * 60 * 60 * 1000;
const MAX_EVENT_FUTURE_SKEW_MS = 24 * 60 * 60 * 1000;

const ALLOWED_ENVELOPE_KEYS = new Set([
  "batch_schema_version",
  "consent_level",
  "events",
  "game_version",
  "mod_id",
  "mod_version",
  "server_install_id",
  "source",
]);

const ALLOWED_EVENT_KEYS = new Set(["name", "properties", "timestamp"]);
const ALLOWED_CONSENT_LEVELS = new Set(["server", "personalized"]);

export function validatePayload(payload) {
  const envelopeError = validateEnvelope(payload);
  if (envelopeError) {
    return envelopeError;
  }

  const events = [];
  const rejected = [];
  for (const event of payload.events) {
    const normalized = normalizeEvent(event, payload);
    if (!normalized.ok) {
      rejected.push(normalized.error);
      continue;
    }

    events.push(normalized.event);
  }

  return { ok: true, events, rejected };
}

function validateEnvelope(payload) {
  if (!isPlainObject(payload)) {
    return invalid("invalid_payload");
  }

  if (!hasOnlyKeys(payload, ALLOWED_ENVELOPE_KEYS)) {
    return invalid("unknown_envelope_key");
  }

  if (payload.source !== "thebasics" || payload.batch_schema_version !== 1 || payload.mod_id !== "thebasics") {
    return invalid("invalid_envelope");
  }

  if (!isVersionString(payload.mod_version) || !isVersionString(payload.game_version)) {
    return invalid("invalid_envelope_version");
  }

  if (!isServerInstallId(payload.server_install_id)) {
    return invalid("invalid_server_install_id");
  }

  if (!ALLOWED_CONSENT_LEVELS.has(payload.consent_level)) {
    return invalid("invalid_consent_level");
  }

  if (!Array.isArray(payload.events) || payload.events.length === 0 || payload.events.length > MAX_EVENTS) {
    return invalid("invalid_event_count");
  }
  return null;
}

function normalizeEvent(event, envelope) {
  if (!isPlainObject(event) || !isAllowedEvent(event.name)) {
    return invalid("invalid_event_name");
  }

  if (!hasOnlyKeys(event, ALLOWED_EVENT_KEYS)) {
    return invalid("unknown_event_key");
  }

  const timestampError = validateTimestamp(event.timestamp);
  if (timestampError) {
    return timestampError;
  }

  if (!isPlainObject(event.properties)) {
    return invalid("invalid_event_properties");
  }

  const propertiesError = eventPropertiesError(event.name, event.properties);
  if (propertiesError) {
    return invalid(propertiesError);
  }

  const properties = {
    distinct_id: envelope.server_install_id,
    server_install_id: envelope.server_install_id,
    "$geoip_disable": true,
    "$process_person_profile": false,
  };

  for (const [key, value] of Object.entries(event.properties)) {
    const error = propertyError(event.name, key, envelope.consent_level);
    if (error) {
      return invalid(error);
    }

    const normalized = normalizePropertyValue(key, value);
    if (!normalized.ok) {
      return normalized;
    }

    properties[key] = normalized.value;
  }

  properties.mod_id = "thebasics";
  properties.analytics_consent_level = envelope.consent_level;

  return {
    ok: true,
    event: {
      event: event.name,
      properties,
      timestamp: event.timestamp,
    },
  };
}

function validateTimestamp(timestamp) {
  const timestampMs = typeof timestamp === "string" && timestamp.length <= 64
    ? Date.parse(timestamp)
    : NaN;
  if (Number.isNaN(timestampMs)) {
    return invalid("invalid_event_timestamp");
  }

  const now = Date.now();
  if (timestampMs < now - MAX_EVENT_AGE_MS || timestampMs > now + MAX_EVENT_FUTURE_SKEW_MS) {
    return invalid("event_timestamp_out_of_range");
  }
  return null;
}

function isPlainObject(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

function hasOnlyKeys(value, allowedKeys) {
  return Object.keys(value).every((key) => allowedKeys.has(key));
}

function isServerInstallId(value) {
  return typeof value === "string" && /^[a-f0-9]{32}$/i.test(value);
}
