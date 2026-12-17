import { SESSION_COOKIE_NAME } from "../../src/config.mjs";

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
