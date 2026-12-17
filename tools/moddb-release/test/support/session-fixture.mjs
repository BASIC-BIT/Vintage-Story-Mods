import { FakeSecretsManagerClient, awsError } from "./fake-secrets-manager.mjs";
import { ACCOUNT_SECRET_ID, SESSION_COOKIE_NAME } from "../../src/config.mjs";

export function validSession(overrides = {}) {
  return {
    schemaVersion: 1,
    cookieName: SESSION_COOKIE_NAME,
    cookieValue: "fixture-cookie-never-print",
    capturedAt: "2026-09-03T00:00:00.000Z",
    observedCookieExpiresAt: null,
    modDbValidUntilEstimate: "2026-09-17T00:00:00.000Z",
    validatedAt: "2026-09-03T00:00:00.000Z",
    validatedAccount: "basic",
    ...overrides,
  };
}

export function fakeSessionStore({ current, login, acceptsLoginUpdate = false, currentVersionId = "v-old", promoteError = null, loginError = null, labelFirstCurrent = true } = {}) {
  const client = new FakeSecretsManagerClient();
  const state = { current, currentVersionId };
  client.respond("GetSecretValueCommand", (input) => {
    if (input.SecretId === ACCOUNT_SECRET_ID) {
      if (loginError) throw loginError;
      return { SecretString: JSON.stringify(login), VersionId: "login-v1" };
    }
    if (state.current === null) throw awsError("ResourceNotFoundException");
    return { SecretString: JSON.stringify(state.current), VersionId: state.currentVersionId };
  });
  client.respond("PutSecretValueCommand", (input) => {
    if (acceptsLoginUpdate && input.SecretId === ACCOUNT_SECRET_ID) return { VersionId: "login-v2" };
    state.pending = JSON.parse(input.SecretString);
    // Real Secrets Manager attaches AWSCURRENT to the first version of an
    // empty secret whatever VersionStages asked for (labelFirstCurrent=false
    // models the documented behaviour, where it stays AWSPENDING only).
    if (state.current === null && labelFirstCurrent) {
      state.current = state.pending;
      state.currentVersionId = "v-candidate";
    }
    return { VersionId: "v-candidate" };
  });
  client.respond("UpdateSecretVersionStageCommand", (input) => {
    if (promoteError) throw promoteError;
    state.current = state.pending;
    state.currentVersionId = input.MoveToVersionId;
    return {};
  });
  return { client, state, commands: () => client.calls.map((call) => call.name) };
}
