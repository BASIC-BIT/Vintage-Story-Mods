const MAX_DEFAULT_PROPERTIES = 24;
const MAX_CONFIG_PROPERTIES = 100;

const ALLOWED_EVENTS = new Set([
  "analytics consent changed",
  "mod failure",
  "command used",
  "config snapshot",
  "feature used",
  "player session ended",
  "player session started",
  "server started",
  "server stopped",
  "setup wizard journey",
]);

export const TELEPORT_BUCKET_PROPERTIES = Object.freeze([
  "back_cooldown_seconds_bucket",
  "back_expires_after_seconds_bucket",
  "back_warmup_seconds_bucket",
  "home_cooldown_seconds_bucket",
  "home_warmup_seconds_bucket",
  "max_homes_bucket",
  "spawn_cooldown_seconds_bucket",
  "spawn_warmup_seconds_bucket",
  "stuck_cooldown_seconds_bucket",
  "stuck_reminder_interval_seconds_bucket",
  "stuck_warmup_seconds_bucket",
  "top_cooldown_seconds_bucket",
  "top_warmup_seconds_bucket",
  "tpa_cooldown_hours_bucket",
  "tpa_timeout_minutes_bucket",
  "tpa_warmup_seconds_bucket",
]);

const TELEPORT_BOOLEAN_PROPERTIES = new Set([
  "back_custom_privilege",
  "back_requires_temporal_gear",
  "home_custom_privilege",
  "home_spawn_require_temporal_gear",
  "register_back_command",
  "register_home_commands",
  "register_spawn_commands",
  "register_stuck_command",
  "register_top_command",
  "set_home_custom_privilege",
  "set_spawn_custom_privilege",
  "spawn_custom_privilege",
  "stuck_admin_notify_custom_privilege",
  "stuck_blocked_by_online_custom_privilege",
  "stuck_blocks_when_privilege_online",
  "stuck_custom_privilege",
  "teleport_cancel_warmup_on_damage",
  "teleport_cancel_warmup_on_interaction",
  "top_custom_privilege",
  "top_requires_temporal_gear",
  "tpa_request_custom_privilege",
]);

const TELEPORT_CONFIG_PROPERTIES = new Set([
  ...TELEPORT_BUCKET_PROPERTIES,
  ...TELEPORT_BOOLEAN_PROPERTIES,
]);

export const SCENE_ACTIONS = Object.freeze([
  "placed", "saved", "reader_opened", "marked_read", "marked_unread", "moved", "removed", "bubble_viewed",
]);
const SCENE_COMMON_PROPERTIES = new Set([
  "scene_display_mode", "scene_content", "scene_locked", "scene_body_shown",
]);
const SCENE_ACTION_PROPERTIES = new Map([
  ["placed", new Set(["scene_placement", "scene_mount"])],
  ["moved", new Set(["scene_placement", "scene_mount"])],
  ["saved", new Set(["scene_save_kind"])],
  ["reader_opened", new Set(["scene_read_source"])],
]);
const SCENE_PROPERTIES = new Set([
  ...SCENE_COMMON_PROPERTIES, ...[...SCENE_ACTION_PROPERTIES.values()].flatMap((keys) => [...keys]),
]);

const DICE_BOOLEAN_PROPERTIES = new Set([
  "dice_explode", "dice_reroll", "dice_keep_drop", "dice_success_pool", "dice_arithmetic", "dice_helpers",
]);

const WIZARD_REQUIRED_PROPERTIES = new Set([
  "wizard_run_id", "wizard_sequence", "wizard_step_id", "wizard_action", "pending_restart",
]);
const WIZARD_PROPERTIES = new Set([...WIZARD_REQUIRED_PROPERTIES, "wizard_choice", "wizard_result"]);

const ALLOWED_PROPERTIES = new Set([
  ...WIZARD_PROPERTIES,
  ...DICE_BOOLEAN_PROPERTIES,
  "dice_complexity",
  ...TELEPORT_CONFIG_PROPERTIES,
  ...SCENE_PROPERTIES,
  "enable_scene_markers",
  "action",
  "allow_ooc_toggle",
  "allow_player_nickname_colors",
  "allow_player_nicknames",
  "allow_player_tpa",
  "area",
  "analytics_consent_level",
  "attribute_freeform_messages_to_player_name",
  "character_sheet_field_count_bucket",
  "chat_type",
  "command_name",
  "changed_settings_bucket",
  "disable_nicknames",
  "disable_rp_chat",
  "enable_admin_note_ledger",
  "enable_admin_notes",
  "enable_chatter",
  "enable_character_headshots",
  "enable_character_sheets",
  "enable_distance_font_size",
  "enable_distance_obfuscation",
  "enable_global_ooc",
  "enable_language_system",
  "enable_player_notes",
  "enable_rp_character_slots",
  "enable_sleep_notifications",
  "enable_structured_admin_notes",
  "enable_typing_indicator",
  "error_count_bucket",
  "error_telemetry_allowed",
  "event_schema_version",
  "exception_type",
  "feature_name",
  "field_count_bucket",
  "game_version",
  "headshot_url_allowed",
  "hide_nametag_unless_targeting",
  "language_count_bucket",
  "max_rp_character_slots_bucket",
  "mod_id",
  "mod_version",
  "nametag_requires_line_of_sight",
  "new_consent_level",
  "normalize_proximity_chat_text",
  "online_player_count",
  "online_player_count_bucket",
  "operation",
  "overhead_chat_bubble_mode",
  "performance_telemetry_allowed",
  "personalized_analytics_requested",
  "player_stat_system",
  "prevent_proximity_channel_switching",
  "pseudonymous_player_id",
  "previous_consent_level",
  "previous_session_age_bucket",
  "proximity_chat_as_default",
  "proximity_chat_presentation_mode",
  "recovered",
  "remote_feature_flags_allowed",
  "require_line_of_sight_for_sign_language",
  "result",
  "restart_required_settings_bucket",
  "server_save_announcement_as_notification",
  "server_session_id",
  "session_duration_bucket",
  "session_end_reason",
  "severity",
  "show_headshot_in_nametag",
  "show_nickname_in_nametag",
  "show_player_name_in_nametag",
  "success",
  "tpa_require_temporal_gear",
  "tpa_use_cooldown",
  "tpa_use_timeout",
  "typing_indicator_display_mode",
  "use_general_channel_as_proximity_chat",
  "use_custom_nametag_renderer",
  "warmup_seconds_bucket",
]);

const BOOLEAN_PROPERTIES = new Set([
  "pending_restart",
  ...DICE_BOOLEAN_PROPERTIES,
  ...TELEPORT_BOOLEAN_PROPERTIES,
  "enable_scene_markers",
  "scene_locked",
  "scene_body_shown",
  "allow_ooc_toggle",
  "allow_player_nickname_colors",
  "allow_player_nicknames",
  "allow_player_tpa",
  "attribute_freeform_messages_to_player_name",
  "disable_nicknames",
  "disable_rp_chat",
  "enable_admin_note_ledger",
  "enable_admin_notes",
  "enable_chatter",
  "enable_character_headshots",
  "enable_character_sheets",
  "enable_distance_font_size",
  "enable_distance_obfuscation",
  "enable_global_ooc",
  "enable_language_system",
  "enable_player_notes",
  "enable_rp_character_slots",
  "enable_sleep_notifications",
  "enable_structured_admin_notes",
  "enable_typing_indicator",
  "recovered",
  "error_telemetry_allowed",
  "headshot_url_allowed",
  "hide_nametag_unless_targeting",
  "nametag_requires_line_of_sight",
  "normalize_proximity_chat_text",
  "performance_telemetry_allowed",
  "personalized_analytics_requested",
  "player_stat_system",
  "prevent_proximity_channel_switching",
  "proximity_chat_as_default",
  "remote_feature_flags_allowed",
  "require_line_of_sight_for_sign_language",
  "server_save_announcement_as_notification",
  "show_headshot_in_nametag",
  "show_nickname_in_nametag",
  "show_player_name_in_nametag",
  "success",
  "tpa_require_temporal_gear",
  "tpa_use_cooldown",
  "tpa_use_timeout",
  "use_general_channel_as_proximity_chat",
  "use_custom_nametag_renderer",
]);

const BASE_PROPERTIES = new Set([
  "analytics_consent_level",
  "event_schema_version",
  "game_version",
  "mod_id",
  "mod_version",
  "online_player_count",
  "online_player_count_bucket",
  "server_session_id",
]);

const CONFIG_PROPERTIES = new Set([
  ...BASE_PROPERTIES,
  "enable_scene_markers",
  ...TELEPORT_CONFIG_PROPERTIES,
  "allow_ooc_toggle",
  "allow_player_nickname_colors",
  "allow_player_nicknames",
  "allow_player_tpa",
  "attribute_freeform_messages_to_player_name",
  "character_sheet_field_count_bucket",
  "disable_nicknames",
  "disable_rp_chat",
  "enable_admin_note_ledger",
  "enable_admin_notes",
  "enable_chatter",
  "enable_character_headshots",
  "enable_character_sheets",
  "enable_distance_font_size",
  "enable_distance_obfuscation",
  "enable_global_ooc",
  "enable_language_system",
  "enable_player_notes",
  "enable_rp_character_slots",
  "enable_sleep_notifications",
  "enable_structured_admin_notes",
  "enable_typing_indicator",
  "headshot_url_allowed",
  "hide_nametag_unless_targeting",
  "language_count_bucket",
  "max_rp_character_slots_bucket",
  "nametag_requires_line_of_sight",
  "normalize_proximity_chat_text",
  "overhead_chat_bubble_mode",
  "player_stat_system",
  "prevent_proximity_channel_switching",
  "proximity_chat_as_default",
  "proximity_chat_presentation_mode",
  "require_line_of_sight_for_sign_language",
  "server_save_announcement_as_notification",
  "show_headshot_in_nametag",
  "show_nickname_in_nametag",
  "show_player_name_in_nametag",
  "tpa_require_temporal_gear",
  "tpa_use_cooldown",
  "tpa_use_timeout",
  "typing_indicator_display_mode",
  "use_custom_nametag_renderer",
  "use_general_channel_as_proximity_chat",
]);

const EVENT_PROPERTIES = new Map([
  ["setup wizard journey", new Set([...BASE_PROPERTIES, ...WIZARD_PROPERTIES, "pseudonymous_player_id"])],
  ["analytics consent changed", new Set([
    ...BASE_PROPERTIES,
    "new_consent_level",
    "personalized_analytics_requested",
    "previous_consent_level",
  ])],
  ["command used", new Set([
    ...BASE_PROPERTIES,
    "chat_type",
    "command_name",
    "pseudonymous_player_id",
    "result",
    "success",
  ])],
  ["config snapshot", CONFIG_PROPERTIES],
  ["feature used", new Set([
    ...DICE_BOOLEAN_PROPERTIES,
    "dice_complexity",
    ...BASE_PROPERTIES,
    ...SCENE_PROPERTIES,
    "action",
    "chat_type",
    "changed_settings_bucket",
    "error_count_bucket",
    "feature_name",
    "field_count_bucket",
    "language_count_bucket",
    "pseudonymous_player_id",
    "result",
    "restart_required_settings_bucket",
    "success",
    "warmup_seconds_bucket",
  ])],
  ["mod failure", new Set([
    ...BASE_PROPERTIES,
    "area",
    "error_count_bucket",
    "exception_type",
    "operation",
    "previous_session_age_bucket",
    "pseudonymous_player_id",
    "recovered",
    "result",
    "severity",
    "success",
  ])],
  ["player session ended", new Set([
    ...BASE_PROPERTIES,
    "pseudonymous_player_id",
    "session_duration_bucket",
    "session_end_reason",
  ])],
  ["player session started", new Set([
    ...BASE_PROPERTIES,
    "pseudonymous_player_id",
  ])],
  ["server started", new Set([
    ...BASE_PROPERTIES,
    "error_telemetry_allowed",
    "performance_telemetry_allowed",
    "personalized_analytics_requested",
    "remote_feature_flags_allowed",
  ])],
  ["server stopped", BASE_PROPERTIES],
]);

export function isAllowedEvent(name) {
  return ALLOWED_EVENTS.has(name);
}

export function isBooleanProperty(key) {
  return BOOLEAN_PROPERTIES.has(key);
}

export function eventPropertiesError(name, properties) {
  const limit = name === "config snapshot" ? MAX_CONFIG_PROPERTIES : MAX_DEFAULT_PROPERTIES;
  if (Object.keys(properties).length > limit) {
    return "too_many_properties";
  }

  if (name === "setup wizard journey"
      && ![...WIZARD_REQUIRED_PROPERTIES].every((key) => Object.hasOwn(properties, key))) {
    return "missing_wizard_property";
  }

  return scenePropertiesError(name, properties);
}

// Scene observations remain installation-only even under personalized consent.
// Check every action-specific key before validating any individual values.
function scenePropertiesError(name, properties) {
  const isScene = name === "feature used" && properties.feature_name === "scene_markers";
  if (isScene && !SCENE_ACTIONS.includes(properties.action)) {
    return "invalid_scene_action";
  }
  if (!isScene && SCENE_ACTIONS.includes(properties.action)) {
    return "scene_action_without_scene_feature";
  }

  for (const key of Object.keys(properties)) {
    if (isScene && !isScenePropertyAllowed(properties.action, key)) {
      return "property_not_allowed_for_scene_action";
    }
    if (!isScene && SCENE_PROPERTIES.has(key)) {
      return "scene_property_without_scene_feature";
    }
  }
  return null;
}

function isScenePropertyAllowed(action, key) {
  return BASE_PROPERTIES.has(key)
    || ["feature_name", "action", "success", "result"].includes(key)
    || SCENE_COMMON_PROPERTIES.has(key)
    || SCENE_ACTION_PROPERTIES.get(action)?.has(key);
}

export function propertyError(name, key, consentLevel) {
  if (!ALLOWED_PROPERTIES.has(key)) {
    return "unknown_property";
  }
  if (!EVENT_PROPERTIES.get(name)?.has(key)) {
    return "property_not_allowed_for_event";
  }
  if (key === "pseudonymous_player_id" && consentLevel !== "personalized") {
    return "personalized_property_without_consent";
  }
  return null;
}
