import assert from 'node:assert/strict';
import test from 'node:test';
import { monitor, verifyWorker } from './macos.mjs';

test('wait for dispatch metadata and require the expected workflow revision for this parent', async () => {
    const sha = 'a'.repeat(40);
    const run = {
        event: 'workflow_dispatch', path: '.github/workflows/build.yml',
        run_attempt: 1, head_sha: sha, display_title: 'macOS · Kx.Hello 0.1.0 · run 123',
    };
    const wait = () => {};
    const snapshots = [{}, { ...run, display_title: 'Verify NuGet package' }, run];
    await verifyWorker(() => snapshots.shift(), sha, '123', wait);
    assert.equal(snapshots.length, 0);
    await assert.rejects(verifyWorker(() => run, 'b'.repeat(40), '123', wait), /does not match/);
    await assert.rejects(verifyWorker(() => run, sha, '23', wait), /does not match/);
    for (const change of [{ run_attempt: 2 }, { path: '.github/workflows/ci.yml' },
        { event: 'push' }, { display_title: null }]) {
        await assert.rejects(verifyWorker(() => ({ ...run, ...change }), sha, '123', wait), /does not match/);
    }
});

const queued = {
    name: 'macOS consumer', labels: ['macos-latest'], id: 75, run_attempt: 1,
    runner_name: null, runner_id: null, steps: [], status: 'queued', conclusion: null,
    created_at: '2026-12-18T17:12:57Z', started_at: '2026-12-18T17:12:57Z',
};
const running = { ...queued, runner_id: 1, runner_name: 'mac', status: 'in_progress', steps: [{ status: 'in_progress' }] };
const finished = (conclusion, job = running) => ({ ...job, status: 'completed', conclusion });
const cancelled = finished('cancelled', { ...queued, runner_id: 0, runner_name: '' });

test('superseded parents clean up only their idle workers and never issue a result', async () => {
    for (const job of [queued, running, finished('success')]) {
        let count = 0;
        const result = await monitor({ read: () => [job], cancel: () => count++, cleanup: true });
        assert.equal(result, undefined);
        assert.equal(count, job === queued ? 1 : 0);
    }
});

function simulate(state, cancel = () => {}) {
    let time = 0;
    let requested = false;
    return monitor({
        now: () => time,
        wait: async ms => { time += ms; },
        read: async () => [{ name: 'pack', conclusion: 'skipped' }, ...state(time, requested)],
        cancel: async () => {
            assert.equal(requested, false);
            requested = true;
            await cancel(time);
        },
    });
}

test('allow only cancellation requested after five continuous minutes without a runner', async () => {
    const status = await simulate((ms, requested) => {
        if (ms < 20_000) return []; // delayed API job registration
        return [requested && ms >= 340_000 ? cancelled : queued];
    }, time => assert.equal(time, 320_000));
    assert.equal(status, 'deferred');
});

test('wait for a runner assigned just before the deadline even if execution exceeds five minutes', async () => {
    const status = await simulate(ms => [ms < 290_000 ? queued : ms < 620_000 ? running : finished('success')],
        () => assert.fail('execution is not queue time'));
    assert.equal(status, 'verified');
});

test('block cancellations with evidence of execution or no matching cancellation request', async () => {
    await assert.rejects(simulate(() => [cancelled]), /cancelled/);
    for (const job of [finished('cancelled'), { ...cancelled, steps: [{}] }, { ...cancelled, runner_id: 4 }]) {
        await assert.rejects(simulate((_, requested) => [requested ? job : queued]), /cancelled/);
    }
    await assert.rejects(simulate((_, requested) => [requested ? cancelled : queued],
        () => { throw new Error('403'); }), /403/);
});

test('block failures, skips, execution timeouts, ambiguous state and replaced runs', async () => {
    for (const result of ['failure', 'timed_out', 'skipped', 'neutral']) {
        await assert.rejects(simulate(() => [finished(result)]), new RegExp(result));
    }
    await assert.rejects(simulate(() => []), /Unexpected/);
    await assert.rejects(simulate(() => [queued, queued]), /Unexpected/);
    await assert.rejects(simulate(ms => [ms === 0 ? queued : { ...queued, id: 76 }]), /Unexpected/);
    await assert.rejects(simulate(() => [{ ...queued, run_attempt: 2 }]), /Unexpected/);
    await assert.rejects(simulate(() => [{ ...queued, runner_name: undefined }]), /Timed out/);
    await assert.rejects(simulate(() => [queued]), /Timed out/);
});
