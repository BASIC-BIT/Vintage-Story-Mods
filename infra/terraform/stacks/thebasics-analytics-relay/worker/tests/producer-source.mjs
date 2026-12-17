import assert from "node:assert/strict";
import { readFileSync, readdirSync } from "node:fs";

const sourceRoot = new URL(
  "../../../../../../mods-dll/thebasics/src/",
  import.meta.url,
);
const knownDynamicExpressions = new Set([
  '"send_" + modeName',
  '"enter_" + mode.ToString().ToLowerInvariant()',
  '"set_" + mode.ToString().ToLowerInvariant()',
  '"tp" + commandName',
  '"warmup_cancelled_" + reason',
  'commandName + "_warmup_start"',
  'refusalLangKey ?? "unknown"',
  "action",
  "commandName",
  "featureAction",
  "featureName",
  "modeName",
  "nameError.ErrorCode",
  "normalizedResultCode",
  "languageOperation",
  "outcome",
  "result",
  "result.ErrorCode ?? \"warmup_failed\"",
  "surface",
]);

export function readProducer(relativePath) {
  return readFileSync(new URL(relativePath, sourceRoot), "utf8");
}

export function readSources(directory = sourceRoot) {
  return readdirSync(directory, { withFileTypes: true }).flatMap((entry) => {
    const child = new URL(entry.name + (entry.isDirectory() ? "/" : ""), directory);
    if (entry.isDirectory()) {
      return readSources(child);
    }

    return entry.name.endsWith(".cs") ? [readFileSync(child, "utf8")] : [];
  });
}

export function currentConfigSnapshotProperties() {
  const source = readProducer("ModSystems/Analytics/AnalyticsService.cs");
  const snapshot = source.match(
    /Track\("config snapshot", new Dictionary<string, object>\s*\{([\s\S]*?)\n\s*\}\);/,
  );

  assert.ok(snapshot, "missing TrackConfigSnapshot properties");
  const keys = [...snapshot[1].matchAll(/\["([^"]+)"\]\s*=/g)].map(
    (match) => match[1],
  );
  assert.ok(keys.length > 0, "empty TrackConfigSnapshot properties");

  return Object.fromEntries(keys.map((key) => [key, configValue(key)]));
}

function configValue(key) {
  if (key.endsWith("_bucket")) {
    return "0";
  }

  return {
    overhead_chat_bubble_mode: "RpText",
    proximity_chat_presentation_mode: "StandardRoleplay",
    typing_indicator_display_mode: "Both",
  }[key] ?? false;
}

// Scan one call, keeping nested calls, initializers and generic types intact.
function parseCall(source, start) {
  const args = [];
  let depth = 1;
  let inString = false;
  for (let index = start; index < source.length; index += 1) {
    const character = source[index];
    if (character === '"' && source[index - 1] !== "\\") {
      inString = !inString;
      continue;
    }
    if (inString) continue;
    if ("([{<".includes(character)) {
      depth += 1;
    } else if (")]}>".includes(character)) {
      depth -= 1;
      if (depth === 0) {
        args.push(source.slice(start, index));
        return { args, end: index + 1 };
      }
    } else if (character === "," && depth === 1) {
      args.push(source.slice(start, index));
      start = index + 1;
    }
  }

  throw new Error("Unterminated analytics producer call");
}

function callArguments(source, methodName) {
  const calls = [];
  const needle = `${methodName}(`;
  let searchFrom = 0;

  while ((searchFrom = source.indexOf(needle, searchFrom)) >= 0) {
    const lineStart = source.lastIndexOf("\n", searchFrom) + 1;
    const linePrefix = source.slice(lineStart, searchFrom);
    searchFrom += needle.length;
    if (/\b(?:public|private|protected|internal)\b/.test(linePrefix)) continue;
    const { args, end } = parseCall(source, searchFrom);
    calls.push(args);
    searchFrom = end;
  }

  return calls;
}

function* producerCalls(source, specs) {
  for (const [method, ...fields] of specs) {
    for (const args of callArguments(source, method)) {
      yield { args, fields };
    }
  }
}

function argument(args, index, name) {
  const named = args.find((value) => new RegExp(`^\\s*${name}\\s*:`).test(value));
  if (named) {
    return named.replace(new RegExp(`^\\s*${name}\\s*:`), "").trim();
  }

  const positional = args.filter((value) => !/^\s*\w+\s*:/.test(value));
  return positional[index]?.trim();
}

export function addLiteralValues(target, expression) {
  if (!expression) {
    return;
  }

  const normalizedExpression = expression.replace(/\s+/g, " ").trim();

  const exact = normalizedExpression.match(/^"([^"]+)"$/s);
  if (exact) {
    target.add(exact[1]);
    return;
  }

  if (normalizedExpression.includes("?") && !normalizedExpression.includes("+")) {
    for (const match of normalizedExpression.matchAll(/"([^"]+)"/g)) {
      target.add(match[1]);
    }
    return;
  }

  if (knownDynamicExpressions.has(normalizedExpression)) {
    return;
  }

  throw new Error(`Unsupported analytics contract expression: ${normalizedExpression}`);
}

// Resolve the feature and action together. Identical action labels can belong
// to different features, and each invocation has its own possible values.
function appendFeatureActions(pairs, args, [featureIndex, featureName, actionIndex, actionName]) {
  const features = new Set();
  const actions = new Set();
  addLiteralValues(features, featureIndex === null ? '"scene_markers"' : argument(args, featureIndex, featureName));
  addLiteralValues(actions, argument(args, actionIndex, actionName));
  for (const feature_name of features) {
    for (const action of actions) pairs.push({ feature_name, action });
  }
}

export function featureActionContracts(sources) {
  const pairs = [];
  const specs = [
    ["AnalyticsService.TrackFeatureUsed", 0, "featureName", 1, "action"],
    ["SendThroughPipeline", 2, "featureName", 3, "featureAction"],
    ["SceneAnalytics.Track", null, null, 1, "action"],
  ];
  for (const source of sources) {
    for (const { args, fields } of producerCalls(source, specs)) {
      appendFeatureActions(pairs, args, fields);
    }
  }
  return pairs;
}

export function currentProducerContracts() {
  const contracts = {
    action: new Set([
      "back_warmup_start", "home_warmup_start", "request_bring", "request_goto",
      "send_chat_tab", "send_normal", "send_whisper", "send_yell", "set_emote",
      "set_globalooc", "set_normal", "set_ooc", "set_whisper", "set_yell",
      "spawn_warmup_start", "stuck_warmup_start", "top_warmup_start",
    ]),
    area: new Set(),
    command_name: new Set(["tpa", "tpahere"]),
    feature_name: new Set(),
    operation: new Set([
      "enter_emote", "enter_globalooc", "enter_normal", "enter_ooc",
      "enter_whisper", "enter_yell",
    ]),
    result: new Set([
      "help", "disabled", "invalid_input", "rate_limited",
      "back_expired", "back_not_set", "failure", "home-name-invalid",
      "home-name-required", "home-name-too-long", "player-required", "success",
      "teleport-unavailable", "teleport-warmup-active", "thebasics:chat-gooc-disabled",
      "thebasics:chat-ooc-disabled", "thebasics:chat-ooc-mode-no-privilege",
      "thebasics:chat-override-rp-disabled", "thebasics:chat-type-rptext-disabled",
      "unknown", "warmup_cancelled_cancelled", "warmup_cancelled_cleared",
      "warmup_cancelled_damage", "warmup_cancelled_death", "warmup_cancelled_denied",
      "warmup_cancelled_disconnect", "warmup_cancelled_interaction",
      "warmup_cancelled_movement", "warmup_cancelled_playerrejoin",
      "warmup_cancelled_timeout", "warmup_failed",
    ]),
    severity: new Set(),
  };
  const specs = [
    ["SceneAnalytics.Track", ["action", 1, "action"]],
    ["AnalyticsService.TrackCommandUsed", ["command_name", 0, "commandName"], ["result", 2, "result"]],
    ["AnalyticsService.TrackFeatureUsed", ["feature_name", 0, "featureName"], ["result", 3, "result"]],
    ["AnalyticsService.TrackFailure", ["area", 0, "area"], ["operation", 1, "operation"], ["severity", 2, "severity"], ["result", 3, "result"]],
    ["AnalyticsService.TrackPlayerFailure", ["area", 1, "area"], ["operation", 2, "operation"], ["severity", 3, "severity"], ["result", 4, "result"]],
    ["TrackLanguageStateInvariantOutcome", ["operation", 0, "operation"]],
    ["TrackConfigEditorFailure", ["area", 1, "featureName"], ["operation", 2, "action"]],
    ["TrackHomeSpawnFailure", ["command_name", 1, "commandName"], ["action", 2, "featureAction"], ["result", 3, "result"]],
    ["TrackTpaFailure", ["command_name", 1, "commandName"], ["action", 2, "action"], ["result", 3, "result"]],
    ["SendThroughPipeline", ["command_name", 1, "surface"], ["feature_name", 2, "featureName"], ["area", 2, "featureName"], ["operation", 1, "surface"]],
  ];

  for (const source of readSources()) {
    for (const { args, fields } of producerCalls(source, specs)) {
      for (const [field, index, name] of fields) {
        addLiteralValues(contracts[field], argument(args, index, name));
      }
    }

    for (const match of source.matchAll(/public const string \w+ = "([^"]+)";/g)) {
      if (source.includes("class HeadshotErrorCodes")) {
        contracts.result.add(match[1]);
      }
    }
  }

  return contracts;
}
