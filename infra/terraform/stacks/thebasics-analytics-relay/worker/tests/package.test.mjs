import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { registerHooks } from "node:module";
import { test } from "node:test";

test("the Terraform manifest contains exactly the relay's runtime modules", async () => {
  const root = new URL("../", import.meta.url);
  const manifest = JSON.parse(readFileSync(new URL("modules.json", root), "utf8"));
  const loaded = new Set();
  // Run in its own test process so a cached import cannot hide a dependency.
  const hook = registerHooks({
    load(url, context, nextLoad) {
      assert.ok(url.startsWith(root.href), `Worker dependency outside the bundle: ${url}`);
      const name = url.slice(root.href.length);
      assert.ok(!name.startsWith("tests/") && !name.endsWith(".test.mjs"), name);
      loaded.add(name);
      return nextLoad(url, context);
    },
  });
  try {
    await import("../analytics-relay.mjs");
  } finally {
    hook.deregister();
  }
  assert.deepEqual(manifest, [...loaded].sort());
});
