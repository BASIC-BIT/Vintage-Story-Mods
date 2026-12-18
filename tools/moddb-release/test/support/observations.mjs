import assert from "node:assert/strict";
import { after } from "node:test";
import { BrokerError } from "../../src/contracts.mjs";

export function captureProcessOutput() {
  const chunks = [];
  for (const stream of [process.stdout, process.stderr]) {
    const original = stream.write;
    stream.write = (chunk, ...rest) => {
      chunks.push(String(chunk));
      return original.call(stream, chunk, ...rest);
    };
    after(() => { stream.write = original; });
  }
  return chunks;
}

export function guardProcessOutput(fixtures) {
  const processOutput = captureProcessOutput();
  after(() => {
    const output = processOutput.join("");
    for (const fixture of fixtures) {
      assert.equal(output.includes(fixture), false, "fixture credential reached process output");
    }
  });
}

export const dump = (value) =>
  value instanceof Error
    ? [String(value), value.stack, JSON.stringify(value), JSON.stringify(Object.getOwnPropertyNames(value).map((k) => String(value[k])))].join("\n")
    : JSON.stringify(value);

export async function rejectsWithCode(promise, code) {
  let caught;
  try {
    await promise;
  } catch (error) {
    caught = error;
  }
  assert.ok(caught instanceof BrokerError, "expected a BrokerError");
  assert.equal(caught.code, code);
  return caught;
}
