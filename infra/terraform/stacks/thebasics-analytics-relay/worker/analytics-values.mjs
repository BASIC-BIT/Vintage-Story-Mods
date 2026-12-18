import { isBooleanProperty, SCENE_ACTIONS, TELEPORT_BUCKET_PROPERTIES } from "./analytics-contract.mjs";

const MAX_STRING_LENGTH = 256;
const MAX_ONLINE_PLAYER_COUNT = 10_000;
const COUNT_BUCKET_VALUES = new Set(["0", "1-5", "6-10", "11-20", "21-50", "51-100", "101+"]);

const WIZARD_STEPS = new Set([
  "invitation", "start", "hub", "review", "finish", "advanced",
  "chat.basics", "chat.language", "chat.ranges", "chat.obfuscation", "chat.tabs",
  "chat.languageaccess", "chat.signlanguage",
  "chat.wording", "chat.shortcuts", "chat.colors", "chat.languageeditor",
  "chat.textappearance", "chat.occlusion", "chat.voices", "chat.tts",
  "teleport.tools", "teleport.utilities", "teleport.requests", "teleport.requesttiming",
  "teleport.homes", "teleport.spawn", "teleport.top", "teleport.back", "teleport.stuck",
  "teleport.stuckpolicy", "teleport.warmup",
  "notifications.savestart", "notifications.savefinish", "notifications.sleep",
  "notifications.deaths",
  "appearance.bubbles", "appearance.typing", "appearance.names", "appearance.nametagcolors",
  "map.visibility", "characters.sheets", "characters.access", "characters.slots",
  "characters.builder",
  "roleplay.dice", "roleplay.scenemarkers", "roleplay.spectators", "roleplay.nicknamechanges", "roleplay.nicknamerules",
  "roleplay.descriptions",
  "server.history", "server.retention", "server.staffnotes", "server.personalnotes", "server.notelimits", "server.stats",
  "server.integrations", "server.diagnostics",
]);
const WIZARD_ACTIONS = new Set([
  "offered", "dismissed", "started", "opened", "viewed", "choice", "back", "skip",
  "advanced", "close", "closed", "save_requested", "save_timeout", "save_failed",
  "saved", "conflict", "failed", "validation_failed", "completed",
  "sheet_select", "sheet_add", "sheet_remove", "sheet_move", "sheet_preview", "sheet_reset",
]);
const WIZARD_CHOICES = new Set([
  "on", "off", "chat", "popup", "edited", "StandardRoleplay", "SimpleSpeech", "PlainProximity", "Prose",
  "option0", "option1", "option2", "option3", "option4", "option5", "option6", "option7",
  "option8", "option9", "option10", "option11", "option12", "option13", "option14", "option15",
]);
const WIZARD_RESULTS = new Set([
  "success", "conflict", "validation_failed", "write_failed", "failure", "timeout",
  "cancelled", "unauthorized", "saved_live", "saved_pending_restart",
]);

const ALLOWED_STRING_VALUES = new Map([
  ["wizard_step_id", WIZARD_STEPS],
  ["wizard_action", WIZARD_ACTIONS],
  ["wizard_choice", WIZARD_CHOICES],
  ["wizard_result", WIZARD_RESULTS],
  ...TELEPORT_BUCKET_PROPERTIES.map((key) => [key, COUNT_BUCKET_VALUES]),
  ["action", new Set([
    ...SCENE_ACTIONS,
    "accept",
    "accept_warmup_start",
    "add",
    "admin_add",
    "admin_list",
    "admin_remove",
    "admin_semantic_progress",
    "admin_set",
    "admin_set_bucket",
    "admin_set_skill",
    "allow_incoming",
    "back",
    "back_warmup_start",
    "cancel",
    "clear",
    "clear_all",
    "clear_background",
    "clear_border",
    "clear_incoming",
    "clear_one",
    "delete_home",
    "deny",
    "disable",
    "disallow_incoming",
    "enable",
    "home",
    "home_warmup_start",
    "list",
    "list_homes",
    "place",
    "remove",
    "reload",
    "request",
    "request_bring",
    "request_goto",
    "save",
    "send",
    "send_chat_tab",
    "send_normal",
    "send_whisper",
    "send_yell",
    "semantic_progress",
    "set",
    "set_background",
    "set_border",
    "set_durability",
    "set_emote",
    "set_globalooc",
    "set_home",
    "set_normal",
    "set_ooc",
    "set_spawn",
    "set_whisper",
    "set_yell",
    "spawn",
    "spawn_warmup_start",
    "stuck",
    "stuck_warmup_start",
    "top",
    "top_warmup_start",
    "upload",
    "view_other",
    "view_own",
  ])],
  ["analytics_consent_level", new Set(["server", "personalized"])],
  ["area", new Set([
    "analytics",
    "character_headshot",
    "character_sheet_fields",
    "chat_override_mode",
    "config",
    "config_admin",
    "environment_message",
    "global_ooc",
    "language_config",
    "language_state",
    "ooc",
    "proximity_chat",
    "proximity_emote",
    "rp_character",
    "server",
  ])],
  ["chat_type", new Set(["chat_tab", "envhere", "gooc", "it", "me", "normal", "ooc", "whisper", "yell"])],
  ["character_sheet_field_count_bucket", COUNT_BUCKET_VALUES],
  ["changed_settings_bucket", COUNT_BUCKET_VALUES],
  ["dice_complexity", new Set(["simple", "advanced"])],
  ["command_name", new Set([
    "roll", "proll",
    "addlang",
    "adminaddlang",
    "adminlangprogress",
    "adminlistlang",
    "adminremovelang",
    "adminsetlangbucket",
    "adminsetlangskill",
    "adminsetnickname",
    "adminsetnicknamecolor",
    "back",
    "chatter",
    "chat_tab",
    "clearnametagbackgroundcolor",
    "clearnametagbordercolor",
    "clearnick",
    "clearnickcolor",
    "clearstat",
    "clearstats",
    "cleartpa",
    "delhome",
    "emotemode",
    "envhere",
    "gooc",
    "home",
    "homes",
    "it",
    "langcolor",
    "langprogress",
    "listlang",
    "me",
    "nickname",
    "nametagbackgroundcolor",
    "nametagbordercolor",
    "nickcolor",
    "normal",
    "ooc",
    "ooctoggle",
    "playerstats",
    "removelang",
    "rptext",
    "setdurability",
    "sethome",
    "setspawn",
    "spawn",
    "stuck",
    "top",
    "tpa",
    "tpaccept",
    "tpacancel",
    "tpahere",
    "tpallow",
    "tpdeny",
    "tpalist",
    "whisper",
    "yell",
  ])],
  ["language_count_bucket", COUNT_BUCKET_VALUES],
  ["error_count_bucket", COUNT_BUCKET_VALUES],
  ["field_count_bucket", COUNT_BUCKET_VALUES],
  ["max_rp_character_slots_bucket", COUNT_BUCKET_VALUES],
  ["mod_id", new Set(["thebasics"])],
  ["feature_name", new Set([
    "scene_markers",
    "dice",
    "character_headshot",
    "character_sheet_fields",
    "chat_mode",
    "chat_override_mode",
    "chatter",
    "config_admin",
    "emote_mode",
    "environment_message",
    "global_ooc",
    "home-spawn",
    "language",
    "language_colors",
    "language_config",
    "nametag_style",
    "nickname",
    "nickname_color",
    "ooc",
    "ooc_mode",
    "player_stats",
    "proximity_chat",
    "proximity_emote",
    "repair",
    "rp_text",
    "tpa",
  ])],
  ["online_player_count_bucket", COUNT_BUCKET_VALUES],
  ["operation", new Set([
    "accept",
    "accept_warmup_start",
    "back",
    "back_warmup_start",
    "chat_tab",
    "chat_tab_pipeline",
    "enter_emote",
    "enter_globalooc",
    "enter_normal",
    "enter_ooc",
    "enter_whisper",
    "enter_yell",
    "envhere",
    "gooc",
    "home",
    "home_warmup_start",
    "it",
    "load",
    "join_reconcile",
    "me",
    "normal",
    "ooc",
    "reload",
    "request_bring",
    "request_goto",
    "read_default_language",
    "read_known_languages",
    "save",
    "send_chat_tab",
    "send_normal",
    "send_whisper",
    "send_yell",
    "spawn",
    "spawn_warmup_start",
    "startup",
    "startup_sentinel",
    "stuck",
    "stuck_warmup_start",
    "switch",
    "character_restore",
    "top",
    "top_warmup_start",
    "upload",
    "whisper",
    "yell",
  ])],
  ["overhead_chat_bubble_mode", new Set(["RpText", "Vanilla", "Off"])],
  ["previous_consent_level", new Set(["unknown", "disabled", "server", "personalized"])],
  ["new_consent_level", new Set(["disabled", "server", "personalized"])],
  ["previous_session_age_bucket", new Set(["unknown", "<1m", "1-5m", "5-30m", "30-120m", "120m+"])],
  ["proximity_chat_presentation_mode", new Set(["StandardRoleplay", "SimpleSpeech", "PlainProximity", "Prose"])],
  ["result", new Set([
    "help", "disabled", "invalid_input", "rate_limited",
    "admin_online",
    "bad-options",
    "back_dimension_mismatch",
    "back_expired",
    "back_not_set",
    "blocked",
    "config_unreadable",
    "consume_gear_failed",
    "cooldown",
    "decode_failed",
    "crop-failed",
    "decode-create-failed",
    "decode-failed",
    "decode-zero-dims",
    "dimensions-exceeded",
    "default_language_repaired",
    "default_language_unknown",
    "empty",
    "encode-failed",
    "existing_request",
    "exception",
    "failure",
    "home-name-invalid",
    "home-name-required",
    "home-name-too-long",
    "home_not_set",
    "image-failed",
    "json_string_repaired",
    "load_failed_remote_disabled",
    "load_failed_using_defaults",
    "max_homes",
    "missing_temporal_gear",
    "multiple_requests",
    "no_outgoing_request",
    "no_requests",
    "no_safe_destination",
    "no_transformer_system",
    "options-null",
    "output-too-large",
    "pipeline_exception",
    "pipeline_stopped",
    "player-required",
    "player_unavailable",
    "previous_session_unclean",
    "rejected",
    "request_not_found",
    "resize-failed",
    "restore_failed",
    "rollback_failed",
    "self_teleport",
    "success",
    "target_disabled",
    "target_not_found",
    "target-zero",
    "teleport-unavailable",
    "teleport-warmup-active",
    "teleport_unavailable",
    "thebasics:chat-gooc-disabled",
    "thebasics:chat-ooc-disabled",
    "thebasics:chat-ooc-mode-no-privilege",
    "thebasics:chat-override-rp-disabled",
    "thebasics:chat-type-rptext-disabled",
    "unknown",
    "unsupported-format",
    "update_failed",
    "validation_failed",
    "warmup_cancelled_cancelled",
    "warmup_cancelled_cleared",
    "warmup_cancelled_damage",
    "warmup_cancelled_death",
    "warmup_cancelled_denied",
    "warmup_cancelled_disconnect",
    "warmup_cancelled_interaction",
    "warmup_cancelled_movement",
    "warmup_cancelled_playerrejoin",
    "warmup_cancelled_timeout",
    "warmup_failed",
    "write_failed",
  ])],
  ["scene_display_mode", new Set(["when_targeted", "always_nearby", "on_interaction"])],
  ["scene_content", new Set(["empty", "written"])],
  ["scene_placement", new Set(["fresh", "reused"])],
  ["scene_mount", new Set(["ground", "wall", "ceiling"])],
  ["scene_save_kind", new Set(["empty", "first_content", "edit"])],
  ["scene_read_source", new Set(["placed", "held"])],
  ["warmup_seconds_bucket", COUNT_BUCKET_VALUES],
  ["restart_required_settings_bucket", COUNT_BUCKET_VALUES],
  ["session_duration_bucket", new Set(["<1m", "1-5m", "5-30m", "30-120m", "120m+"])],
  ["session_end_reason", new Set(["disconnect", "server_stop"])],
  ["severity", new Set(["blocked", "critical", "error", "rejected", "warning"])],
  ["typing_indicator_display_mode", new Set(["Icon", "Text", "Both"])],
]);

const STRING_PROPERTIES = new Set([
  "wizard_run_id",
  ...ALLOWED_STRING_VALUES.keys(),
  "exception_type",
  "game_version",
  "mod_version",
  "pseudonymous_player_id",
  "server_session_id",
]);

export function normalizePropertyValue(key, value) {
  if (isBooleanProperty(key)) {
    return typeof value === "boolean" ? { ok: true, value } : invalid("invalid_boolean");
  }

  switch (key) {
    case "event_schema_version":
      return value === 1 ? { ok: true, value } : invalid("invalid_schema_version");
    case "online_player_count":
      return boundedInteger(value, 0, MAX_ONLINE_PLAYER_COUNT, "invalid_online_player_count");
    case "wizard_sequence":
      return boundedInteger(value, 1, 10_000, "invalid_wizard_sequence");
    case "server_session_id":
      return normalizeHexId(value, 32, "invalid_server_session_id");
    case "wizard_run_id":
      return normalizeHexId(value, 32, "invalid_wizard_run_id");
    case "pseudonymous_player_id":
      return normalizeHexId(value, 64, "invalid_pseudonymous_player_id");
    default:
      return normalizeString(key, value);
  }
}

function boundedInteger(value, min, max, error) {
  return Number.isInteger(value) && value >= min && value <= max
    ? { ok: true, value }
    : invalid(error);
}

function normalizeHexId(value, length, error) {
  if (typeof value !== "string" || value.length !== length || !/^[a-f0-9]+$/i.test(value)) {
    return invalid(error);
  }
  return { ok: true, value: value.toLowerCase() };
}

function normalizeString(key, value) {
  if (!STRING_PROPERTIES.has(key)) {
    return invalid("invalid_property_type");
  }

  if (typeof value !== "string" || value.length > MAX_STRING_LENGTH || /[\u0000-\u001f\u007f]/.test(value)) {
    return invalid("invalid_string");
  }

  const allowedValues = ALLOWED_STRING_VALUES.get(key);
  if (allowedValues && !allowedValues.has(value)) {
    return invalid("invalid_string_value");
  }

  if ((key === "mod_version" || key === "game_version") && !isVersionString(value)) {
    return invalid("invalid_version_string");
  }

  return { ok: true, value };
}

export function isVersionString(value) {
  return typeof value === "string" && /^[A-Za-z0-9 ._()+-]{1,64}$/.test(value);
}

export function invalid(error) {
  return { ok: false, error };
}
