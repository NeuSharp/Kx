import assert from 'node:assert/strict';
import test from 'node:test';
import { monitor } from './macos.mjs';

const queued = {
    name: 'macOS consumer', labels: ['macos-latest'], id: 75, run_attempt: 1,
    runner_name: null, runner_id: null, steps: [], status: 'queued', conclusion: null,
    created_at: '2026-12-18T17:12:57Z', started_at: '2026-12-18T17:12:57Z',
};
const running = { ...queued, runner_id: 1, runner_name: 'mac', status: 'in_progress', steps: [{ status: 'in_progress' }] };
const finished = (conclusion, job = running) => ({ ...job, status: 'completed', conclusion });
const cancelled = finished('cancelled', { ...queued, runner_id: 0, runner_name: '' });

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
