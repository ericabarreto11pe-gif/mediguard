/*
 * Headless end-to-end test of the simulated chain (no browser needed):
 * runs the hackathon scenario and checks that QNX reacts as specified.
 *   node scripts/protocol-selftest.mjs
 */
import { SimWorld } from '../src/sim/simWorld.js';

const msgs = [];
const world = new SimWorld((m) => msgs.push(m));
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
let id = 1;
const send = (type, body = {}) => { const m = { v: 1, type, id: id++, src: 'ui', operator: 'Test Nurse', ...body }; world.fromUi(m); return msgs.findLast((x) => x.type === 'verdict' && x.id === m.id); };
const last = (type) => msgs.findLast((m) => m.type === type);
let failures = 0;
const check = (cond, label) => { console.log(`${cond ? 'PASS' : 'FAIL'}  ${label}`); if (!cond) failures++; };
async function until(pred, ms, label) {
  const t0 = Date.now();
  while (Date.now() - t0 < ms) { if (pred()) return check(true, label); await wait(50); }
  return check(false, `${label} (timeout ${ms} ms)`);
}

world.start();
await until(() => last('system_state')?.ctrl_state === 'ACTIVE', 4000, 'Controller boots to ACTIVE');

check(!send('mission_create', { patient_id: 'P-1004', item: 'Morphine 5 mg' }).accepted, 'M4 rejects an item not on the prescription');
const v = send('mission_create', { patient_id: 'P-1004', item: 'Insulin glargine 20 IU', priority: 'URGENT' });
check(v.accepted, `Mission accepted (${v.mission_id})`);
check(!send('mission_create', { patient_id: 'P-1001', item: 'Heparin 5000 IU' }).accepted, 'M3 rejects a second mission while busy');
await until(() => last('payload_state')?.status === 'SECURED', 4000, 'Package loaded and SECURED');
await until(() => (last('robot_state')?.x ?? 0) > 12, 12000, 'Robot travelling down the corridor');

check(send('fault_inject', { fault: 'PACKAGE_UNSTABLE' }).accepted, 'PACKAGE_UNSTABLE injected');
await until(() => last('payload_state')?.status === 'UNSTABLE', 3000, 'Payload Guardian: UNSTABLE');
await until(() => last('system_state')?.ctrl_state === 'WARNING', 1000, 'Controller WARNING with speed limit');
await until(() => last('system_state')?.ctrl_state === 'SAFE_HOLD', 8000, 'Escalation: SLIPPING -> SAFE_HOLD');
check(last('system_state')?.hold_rule === 'P2', `Hold rule is P2 (got ${last('system_state')?.hold_rule})`);
check(!last('payload_state')?.on_ground, 'Package did not fall (stopped in time)');

let r = send('recovery_request', { decision: 'RESUME', confirmed: true });
check(!r.accepted, `Recovery refused while conditions unmet (${r.rule})`);
for (const a of msgs.filter((m) => m.type === 'alert' && m.severity === 'CRITICAL')) send('alert_ack', { alert_id: a.alert_id });
send('fault_clear', { fault: 'ALL' });
await wait(300);
check(send('recovery_action', { action: 'RESECURE_PAYLOAD' }).accepted, 'Re-secure payload accepted');
await until(() => last('payload_state')?.status === 'SECURED', 3000, 'Payload SECURED again');
await wait(3200);
r = send('recovery_request', { decision: 'RESUME', confirmed: true });
check(r.accepted, `Recovery authorised (${r.rule}: ${r.reason})`);
await until(() => last('system_state')?.ctrl_state === 'ACTIVE', 5000, 'Back to ACTIVE after RECOVERY');
await until(() => msgs.some((m) => m.type === 'mission_update' && m.mission.status === 'COMPLETED'), 60000, 'Mission COMPLETED');

// Communication loss
const v2 = send('mission_create', { patient_id: 'P-1002', item: 'Ceftriaxone 1 g' });
check(v2.accepted, 'Second mission accepted');
await until(() => last('robot_state')?.mode === 'MOVING', 6000, 'Robot moving');
send('fault_inject', { fault: 'COMM_LOSS' });
await until(() => last('system_state')?.ctrl_state === 'SAFE_HOLD' && last('system_state')?.hold_rule === 'C1', 2000, 'C1 communication loss -> SAFE_HOLD');
send('fault_clear', { fault: 'COMM_LOSS' });
for (const a of msgs.filter((m) => m.type === 'alert' && m.severity === 'CRITICAL' && !m.acked)) send('alert_ack', { alert_id: a.alert_id });
await wait(3300);
r = send('recovery_request', { decision: 'ABORT_RETURN', confirmed: true });
check(r.accepted, `Abort & return authorised (${r.rule}: ${r.reason})`);

// Drop
await until(() => last('system_state')?.ctrl_state === 'ACTIVE', 5000, 'ACTIVE again');
world.stop();
console.log(failures ? `\n${failures} check(s) failed` : '\nAll checks passed');
process.exit(failures ? 1 : 0);
