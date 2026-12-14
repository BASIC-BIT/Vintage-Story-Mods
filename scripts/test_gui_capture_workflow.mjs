import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import test from 'node:test';

const workflow = readFileSync(new URL('../.github/workflows/gui-capture-report.yml', import.meta.url), 'utf8').split(/\r?\n/);
const AsyncFunction = Object.getPrototypeOf(async function () {}).constructor;
function script(name) {
    const start = workflow.findIndex(line => line.trim() === `- name: ${name}`);
    assert.ok(start >= 0, `Missing workflow step ${name}`);
    const offset = workflow.findIndex((line, index) => index > start && line.trim() === 'script: |');
    const body = [];
    for (const line of workflow.slice(offset + 1)) {
        if (!line.startsWith('            ')) break;
        body.push(line.slice(12));
    }
    const compiled = new AsyncFunction('github', 'context', 'core', 'require', body.join('\n'));
    return (...args) => compiled(...args, createRequire(import.meta.url));
}

test('automatic evidence selection rejects unrelated or stale PR runs before publishing', async () => {
    const select = script('Select immutable evidence and bind automatic runs to the current PR');
    const sha = 'a'.repeat(40), base = 'b'.repeat(40);
    const run = {id: 123, event: 'pull_request', name: 'GUI Captures', repository: {full_name: 'owner/repo'}, head_sha: sha,
        pull_requests: [{number: 7, head: {sha}, base: {sha: base}}]};
    const pr = {number: 7, state: 'open', head: {sha}};
    const context = {eventName: 'workflow_run', repo: {owner: 'owner', repo: 'repo'}, payload: {workflow_run: {id: 123}}};
    const github = {rest: {actions: {getWorkflowRun: async () => ({data: run})}, pulls: {get: async () => ({data: pr})}}};
    const outputs = {};
    const core = {setOutput: (key, value) => outputs[key] = value};
    await select(github, context, core);
    assert.equal(outputs.source_ref, sha);
    assert.equal(outputs.baseline_ref, base);
    assert.equal(outputs.reviewed, 'false');
    assert.equal(outputs.publish, 'true');
    pr.head.sha = 'c'.repeat(40);
    await assert.rejects(select(github, context, core), /no longer the open PR head/);
    pr.head.sha = sha;
    run.name = 'Other workflow';
    await assert.rejects(select(github, context, core), /workflow identity/);
});

test('sticky publication rechecks the exact head immediately before any write', async () => {
    const publish = script('Upsert explicitly selected PR sticky report');
    process.env.PR_NUMBER = '7';
    process.env.EXPECTED_HEAD = 'a'.repeat(40);
    let writes = 0;
    const github = {rest: {pulls: {get: async () => ({data: {state: 'open', head: {sha: 'b'.repeat(40)}}})},
        issues: {createComment: async () => writes++, updateComment: async () => writes++}}};
    await assert.rejects(publish(github, {repo: {owner: 'owner', repo: 'repo'}}, {}), /PR head changed/);
    assert.equal(writes, 0);
});

test('only a successful first attempt with a verified decision may omit captures', async () => {
    const select = script('Select immutable evidence and bind automatic runs to the current PR');
    const sha = 'a'.repeat(40);
    const repo = {full_name: 'owner/repo'};
    const run = {id: 123, run_attempt: 1, conclusion: 'success', event: 'pull_request', name: 'GUI Captures',
        repository: repo, head_sha: sha, pull_requests: [{number: 7, head: {sha}, base: {sha: 'b'.repeat(40)}}]};
    const pr = {number: 7, state: 'open', head: {sha, repo}};
    const context = {eventName: 'workflow_run', repo: {owner: 'owner', repo: 'repo'}, payload: {workflow_run: {id: 123, run_attempt: 1}}};
    const jobs = [{name: 'select-ci / select', conclusion: 'success'}, {name: 'protect-inputs', conclusion: 'success'},
        {name: 'render', conclusion: 'skipped'}];
    const github = {rest: {actions: {
        getWorkflowRun: async () => ({data: run}),
        listJobsForWorkflowRunAttempt: async ({run_id, attempt_number}) => {
            assert.equal(run_id, 123);
            assert.equal(attempt_number, 1);
            return {data: {jobs, total_count: jobs.length}};
        }
    }, pulls: {get: async () => ({data: pr})}}};
    async function selection() {
        const outputs = {};
        await select(github, context, {setOutput: (key, value) => outputs[key] = value});
        assert.equal(outputs.source_ref, sha);
        assert.equal(outputs.reviewed, 'false');
        return outputs.skipped;
    }
    assert.equal(await selection(), 'true');
    for (const [object, key, value] of [[run, 'conclusion', 'failure'], [run, 'run_attempt', 2],
        [context.payload.workflow_run, 'run_attempt', 2], [pr.head, 'repo', {full_name: 'another/repo'}],
        [jobs[0], 'conclusion', 'failure'], [jobs[1], 'conclusion', 'skipped'],
        [jobs[2], 'conclusion', 'success'], [jobs[2], 'conclusion', 'cancelled']]) {
        const original = object[key];
        object[key] = value;
        assert.equal(await selection(), undefined, String(value));
        object[key] = original;
    }
    jobs.pop();
    assert.equal(await selection(), undefined);
});

test('an intentional skip retires stale evidence without creating a new report', async () => {
    const replace = script('Replace stale automatic sticky report when current evidence is unavailable');
    const sha = 'a'.repeat(40);
    Object.assign(process.env, {PR_NUMBER: '7', EXPECTED_HEAD: sha, CAPTURE_RUN: '123', SKIPPED: 'true'});
    const writes = [];
    const comments = [];
    const pr = {state: 'open', head: {sha}};
    const github = {paginate: async () => comments, rest: {pulls: {get: async () => ({data: pr})},
        issues: {createComment: async data => writes.push(data), updateComment: async data => writes.push(data)}}};
    const context = {serverUrl: 'https://github.com', repo: {owner: 'owner', repo: 'repo'}};
    await replace(github, context, {});
    assert.equal(writes.length, 0);
    comments.push({id: 9, user: {login: 'github-actions[bot]'}, body: '<!-- gui-capture-report -->'});
    await replace(github, context, {});
    assert.equal(writes.length, 1);
    assert.equal(writes[0].comment_id, 9);
    assert.ok(writes[0].body.includes(sha));
    assert.match(writes[0].body, /skipped the setup wizard captures/);
    assert.doesNotMatch(writes[0].body, /unavailable/);
    process.env.SKIPPED = '';
    await replace(github, context, {});
    assert.match(writes[1].body, /unavailable/);
    pr.head.sha = 'b'.repeat(40);
    await replace(github, context, {});
    assert.equal(writes.length, 2);
});
