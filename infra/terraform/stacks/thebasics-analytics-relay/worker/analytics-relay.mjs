import { validatePayload } from "./analytics-validation.mjs";

export { validatePayload };
export const CONTRACT_REVISION = 12;

const MAX_BODY_BYTES = 64 * 1024;
const ACCEPTED_PATH = "/v1/events/batch";

export default {
  async fetch(request, env) {
    const url = new URL(request.url);

    if (request.method === "GET" && url.pathname === "/health") {
      return json({
        ok: true,
        service: "thebasics-analytics-relay",
        schema_version: 1,
        contract_revision: CONTRACT_REVISION,
      });
    }

    if (request.method !== "POST" || url.pathname !== ACCEPTED_PATH) {
      return json({ error: "not_found" }, 404);
    }

    const startedAt = Date.now();
    const rejected = checkRequestHeaders(request, env, startedAt);
    if (rejected) {
      return rejected;
    }

    let payload;
    try {
      const body = await request.text();
      if (new TextEncoder().encode(body).byteLength > MAX_BODY_BYTES) {
        return rejectRequest("payload_too_large", 413, startedAt);
      }

      payload = JSON.parse(body);
    } catch {
      return rejectRequest("invalid_json", 400, startedAt);
    }

    const validation = validatePayload(payload);
    if (!validation.ok) {
      return rejectRequest(validation.error, 400, startedAt);
    }

    const batch = {
      startedAt,
      rejectionReasons: countReasons(validation.rejected),
      rejectedEventCount: validation.rejected.length,
    };
    if (validation.events.length === 0) {
      return rejectEmptyBatch(batch);
    }

    return forwardBatch(validation.events, env, batch);
  },
};

function checkRequestHeaders(request, env, startedAt) {
  const contentType = request.headers.get("content-type") || "";
  if (!/^application\/json(?:\s*;|$)/i.test(contentType)) {
    return rejectRequest("unsupported_media_type", 415, startedAt);
  }

  if (!env.POSTHOG_PROJECT_TOKEN) {
    return rejectRequest("relay_not_configured", 503, startedAt);
  }

  const contentLengthHeader = request.headers.get("content-length");
  if (!contentLengthHeader || !/^\d+$/.test(contentLengthHeader)) {
    return rejectRequest("length_required", 411, startedAt);
  }

  const contentLength = Number(contentLengthHeader);
  if (contentLength > MAX_BODY_BYTES) {
    return rejectRequest("payload_too_large", 413, startedAt);
  }
  return null;
}

function rejectEmptyBatch(batch) {
  logBatchOutcome({
    ...batch,
    outcome: "rejected",
    acceptedEventCount: 0,
    requestError: "no_valid_events",
  });
  return json({
    error: "no_valid_events",
    rejected_event_count: batch.rejectedEventCount,
    rejection_reasons: batch.rejectionReasons,
  }, 400);
}

async function forwardBatch(events, env, batch) {
  const counts = { ...batch, forwardedEventCount: events.length };
  const posthogHost = (env.POSTHOG_HOST || "https://us.i.posthog.com").replace(/\/+$/, "");
  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 5000);
  let response;
  try {
    response = await fetch(`${posthogHost}/batch/`, {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify({
        api_key: env.POSTHOG_PROJECT_TOKEN,
        batch: events,
      }),
      signal: controller.signal,
    });
  } catch {
    return upstreamFailure(counts, "upstream_failed");
  } finally {
    clearTimeout(timeout);
  }

  if (!response.ok) {
    return upstreamFailure(counts, "upstream_rejected", response.status);
  }

  logBatchOutcome({
    ...counts,
    outcome: batch.rejectedEventCount === 0 ? "accepted" : "partially_accepted",
    acceptedEventCount: events.length,
    upstreamStatus: response.status,
  });

  if (batch.rejectedEventCount > 0) {
    return json({
      ok: true,
      accepted_event_count: events.length,
      rejected_event_count: batch.rejectedEventCount,
      rejection_reasons: batch.rejectionReasons,
    }, 202);
  }

  return new Response(null, { status: 204 });
}

function upstreamFailure(counts, requestError, upstreamStatus) {
  logBatchOutcome({
    ...counts,
    outcome: "upstream_failed",
    acceptedEventCount: 0,
    requestError,
    upstreamStatus,
  });
  return json({ error: requestError }, 502);
}

function rejectRequest(error, status, startedAt) {
  logBatchOutcome({
    outcome: "rejected",
    acceptedEventCount: 0,
    rejectedEventCount: 0,
    requestError: error,
    startedAt,
  });
  return json({ error }, status);
}

function countReasons(reasons) {
  const counts = {};
  for (const reason of reasons) {
    counts[reason] = (counts[reason] || 0) + 1;
  }

  return counts;
}

function logBatchOutcome({
  outcome,
  acceptedEventCount,
  rejectedEventCount,
  rejectionReasons = {},
  forwardedEventCount = 0,
  requestError = null,
  upstreamStatus = null,
  startedAt,
}) {
  console.log(JSON.stringify({
    service: "thebasics-analytics-relay",
    event: "analytics_batch_processed",
    outcome,
    accepted_event_count: acceptedEventCount,
    rejected_event_count: rejectedEventCount,
    rejection_reasons: rejectionReasons,
    forwarded_event_count: forwardedEventCount,
    request_error: requestError,
    upstream_status: upstreamStatus,
    duration_ms: Math.max(0, Date.now() - startedAt),
  }));
}

function json(body, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "content-type": "application/json; charset=utf-8" },
  });
}
