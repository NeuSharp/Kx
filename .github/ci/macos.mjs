import { appendFileSync } from 'node:fs';
import { setTimeout as sleep } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';

const queueLimit = 5 * 60 * 1000;
const poll = 10_000;

// Actions sometimes sets started_at to created_at even before assigning a runner.
function unassigned(job) {
    return (job.runner_id === null || job.runner_id === 0) &&
        (job.runner_name === null || job.runner_name === '') &&
        Array.isArray(job.steps) && job.steps.length === 0;
}

export async function verifyWorker(readRun, sha, parentId, wait = sleep) {
    if (!/^[0-9a-f]{40}$/.test(sha) || !/^\d+$/.test(parentId)) throw new Error('Invalid parent run');
    // Dispatch can return an ID before the run name and other metadata are populated.
    // Retry only the read for this ID. Never monitor or cancel an unverified run.
    let mismatch;
    for (let attempt = 0; attempt <= 10; attempt++) {
        if (attempt) await wait(3_000);
        const run = await readRun();
        if (run.path !== '.github/workflows/build.yml') mismatch = 'path';
        else if (run.event !== 'workflow_dispatch') mismatch = 'event';
        else if (run.run_attempt !== 1) mismatch = 'run_attempt';
        else if (run.head_sha !== sha) mismatch = 'head_sha';
        else if (!run.display_title?.endsWith(` · run ${parentId}`)) mismatch = 'display_title';
        else return;
    }
    throw new Error(`Dispatched macOS workflow does not match this revision and parent (${mismatch})`);
}

export async function monitor({ read, cancel, now = Date.now, wait = sleep, cleanup = false }) {
    let jobId;
    let queuedSince;
    let cancelRequested = false;
    let assigned = false;
    const start = now();
    const deadline = start + 23 * 60 * 1000;

    while (now() < deadline) {
        const jobs = await read();
        const matches = jobs.filter(job => job.name === 'macOS consumer');
        if (matches.length === 0 && !jobId && now() - start < 60_000 &&
            jobs.every(job => job.conclusion === 'skipped')) {
            // The jobs endpoint may lag the dispatch response.
            await wait(poll);
            continue;
        }
        const [job] = matches;
        if (matches.length !== 1 || !Number.isSafeInteger(job.id) || job.run_attempt !== 1 ||
            !job.labels?.includes('macos-latest') || (jobId && job.id !== jobId) ||
            jobs.some(other => other !== job && other.conclusion !== 'skipped')) {
            throw new Error('Unexpected jobs or attempt in the isolated macOS run');
        }
        jobId = job.id;

        if (cleanup) {
            // A cancelled parent never emits a verification result.
            if (job.status === 'queued' && unassigned(job)) await cancel();
            return;
        }

        if (job.status === 'completed') {
            if (job.conclusion === 'success') return 'verified';
            if (job.conclusion === 'cancelled' && cancelRequested && !assigned && unassigned(job)) {
                return 'deferred';
            }
            throw new Error(`macOS job ${jobId} concluded ${job.conclusion}`);
        }

        if (job.status === 'in_progress' || !unassigned(job)) assigned = true;
        if (job.status === 'queued' && !assigned && !cancelRequested) {
            queuedSince ??= now();
            if (now() - queuedSince >= queueLimit) {
                // Only the run ID returned by this dispatch can be cancelled. A
                // cancellation racing a runner assignment must never count as a pass.
                await cancel();
                cancelRequested = true;
            }
        } else {
            queuedSince = undefined;
        }
        await wait(poll);
    }
    throw new Error('Timed out without a confirmed macOS result');
}

async function main() {
    const env = process.env;
    const endpoint = `${env.GITHUB_API_URL}/repos/${env.GITHUB_REPOSITORY}/actions`;
    async function api(path, body, retries = 2) {
        const response = await fetch(endpoint + path, {
            method: body === undefined ? 'GET' : 'POST',
            headers: {
                Authorization: `Bearer ${env.GH_TOKEN}`,
                'Content-Type': 'application/json',
                'X-GitHub-Api-Version': '2026-03-10',
            },
            body: JSON.stringify(body),
            signal: AbortSignal.timeout(30_000),
        });
        // A new run may not be readable yet. Never replay a dispatch or cancellation.
        if (body === undefined && retries > 0 && (response.status === 404 || response.status >= 500)) {
            await sleep(2_000);
            return api(path, undefined, retries - 1);
        }
        if (!response.ok) throw new Error(`GitHub ${path} returned HTTP ${response.status}`);
        return response;
    }

    const cleanup = process.argv[2] === 'cleanup';
    let id = Number(env.WORKER);
    if (!cleanup) {
        if (!/^\d+$/.test(env.ARTIFACT_ID)) throw new Error('Missing package artifact ID');
        const response = await api('/workflows/build.yml/dispatches', {
            ref: env.WORKFLOW_REF,
            inputs: {
                parent_run_id: env.GITHUB_RUN_ID, artifact_id: env.ARTIFACT_ID,
                package: env.PACKAGE, version: env.VERSION, commit: env.SOURCE,
            },
        });
        id = (await response.json()).workflow_run_id;
    }
    if (!Number.isSafeInteger(id) || id <= 0 || String(id) === env.GITHUB_RUN_ID) {
        throw new Error('Missing unique macOS workflow run ID');
    }
    const url = `${env.GITHUB_SERVER_URL}/${env.GITHUB_REPOSITORY}/actions/runs/${id}`;
    console.log(`Monitoring ${url}`);
    if (!cleanup) appendFileSync(env.GITHUB_OUTPUT, `worker=${id}\n`);
    // The ref supplied to dispatch is mutable. Check the workflow SHA separately
    // from the package source SHA (PR merge commit or an earlier release tag).
    await verifyWorker(async () => (await api(`/runs/${id}`)).json(), env.WORKFLOW_SHA, env.GITHUB_RUN_ID);
    const status = await monitor({
        cleanup,
        read: async () => {
            const response = await api(`/runs/${id}/jobs`);
            const { jobs, total_count } = await response.json();
            if (jobs.length !== total_count) throw new Error('Incomplete macOS job list');
            return jobs;
        },
        cancel: async () => {
            const receipt = await api(`/runs/${id}/cancel`, {});
            if (receipt.status !== 202) throw new Error('Cancellation was not accepted');
        },
    });
    if (cleanup) return;
    if (status === 'deferred') {
        console.log('::warning::macOS was unassigned for five minutes. Installation verification is pending.');
    }
    appendFileSync(env.GITHUB_STEP_SUMMARY, `[macOS installation](${url}) — **${status}**\n`);
    appendFileSync(env.GITHUB_OUTPUT, `status=${status}\n`);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) await main();
