import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { registerHooks } from "node:module";
import { test } from "node:test";

test("the Terraform manifest contains exactly the relay's runtime modules", async () => {
  const root = new URL("../", import.meta.url);
  const manifest = JSON.parse(readFileSync(new URL("modules.json", root), "utf8"));
  const entry = new URL("analytics-relay.mjs", root).href;
  const loaded = new Set();
  // Follow only imports from the Worker, including those first reached while serving a request.
  const hook = registerHooks({
    resolve(specifier, context, nextResolve) {
      const result = nextResolve(specifier, context);
      const { url } = result;
      if (url !== entry && !loaded.has(context.parentURL)) return result;
      assert.ok(url.startsWith(root.href), `Worker dependency outside the bundle: ${url}`);
      const name = url.slice(root.href.length);
      assert.ok(!name.startsWith("tests/") && !name.endsWith(".test.mjs"), name);
      loaded.add(url);
      return result;
    },
  });
  try {
    const { default: worker } = await import(entry);
    const fixtures = await import("./relay-fixtures.mjs");
    const { upstreamCalls } = fixtures.captureRelay();
    try {
      const health = await worker.fetch(new Request("https://relay.test/health"), {});
      assert.equal(health.status, 200);
      const response = await fixtures.postBatch(fixtures.runtimeEnvelope([fixtures.commandEvent("sethome")]));
      assert.equal(response.status, 204);
      assert.equal(upstreamCalls.length, 1);
    } finally {
      fixtures.restoreRelay();
    }
  } finally {
    hook.deregister();
  }
  assert.deepEqual(manifest, [...loaded].map((url) => url.slice(root.href.length)).sort());
});
