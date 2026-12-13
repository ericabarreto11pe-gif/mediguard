import { useEffect, useRef, useState } from 'react';
import { useStore } from '../state/store.jsx';
import { Card, Pill } from '../components/ui.jsx';

const FAULTS = [
  { id: 'PACKAGE_UNSTABLE', title: 'Simulate unstable package', where: 'Unity physics', expect: 'P1 WARNING: speed limited to 40 %. If it starts to slip: P2 SAFE_HOLD before it falls.' },
  { id: 'PACKAGE_DROP', title: 'Simulate package drop', where: 'Unity physics', expect: 'P3 CRITICAL: SAFE_HOLD, incident opened, staff must inspect the package.' },
  { id: 'PACKAGE_LOST', title: 'Simulate package lost', where: 'Unity physics', expect: 'P4 CRITICAL after 1 s without detection: SAFE_HOLD.' },
  { id: 'COMM_LOSS', title: 'Simulate communication loss', where: 'Bridge / network', expect: 'C1: QNX gets no telemetry for 500 ms → SAFE_HOLD. Unity freezes itself after 400 ms.' },
  { id: 'NETWORK_DELAY', title: 'Simulate network delay (450 ms)', where: 'Bridge / network', expect: 'C2 WARNING: latency above 300 ms, speed limited to 50 %.' },
  { id: 'UNITY_CRASH', title: 'Simulate robot simulator crash', where: 'Unity process', expect: 'C1 SAFE_HOLD. When cleared, Unity restarts frozen and waits for an authorised recovery.' },
  { id: 'SENSOR_FREEZE', title: 'Freeze payload sensors', where: 'Unity sensors', expect: 'P5: stale payload data for 1 s → SAFE_HOLD (unknown = unsafe).' },
  { id: 'OBSTACLE', title: 'Person steps in front of robot', where: 'Unity scene', expect: 'O1 WARNING: robot paused, resumes by itself when the path is clear (6 s).' },
];

const DEMO = [
  'Nurse creates a delivery to room 204',
  'QNX validates the mission (M1–M5)',
  'Unity robot leaves the pharmacy with the package',
  'The package becomes unstable (fault injected)',
  'Payload Guardian detects the anomaly',
  'QNX imposes SAFE_HOLD',
  'Command Center shows the critical alert and incident',
  'Staff reviews and authorises a controlled recovery',
  'QNX verifies the recovery conditions and resumes',
];

function useDemo() {
  const { state, send } = useStore();
  const [running, setRunning] = useState(false);
  const seen = useRef(new Set());
  const injected = useRef(false);
  const missionId = useRef(null);
  const [, force] = useState(0);

  const start = async () => {
    seen.current = new Set(); injected.current = false; missionId.current = null; setRunning(true);
    const v = await send('mission_create', { patient_id: 'P-1004', item: 'Insulin glargine 20 IU', priority: 'URGENT', notes: 'Hackathon demo scenario' });
    if (v.accepted) { missionId.current = v.mission_id; seen.current.add(0); } else setRunning(false);
    force((x) => x + 1);
  };

  useEffect(() => {
    if (!running || !missionId.current) return;
    const s = seen.current;
    const m = state.missions.find((x) => x.mission_id === missionId.current);
    if (!m) return;
    const mark = (i) => s.add(i);
    if (m.history.some((h) => h.status === 'VALIDATED')) mark(1);
    if (m.history.some((h) => h.status === 'IN_TRANSIT')) mark(2);
    if (!injected.current && m.status === 'IN_TRANSIT' && (state.robot?.x ?? 0) > 15) {
      injected.current = true;
      send('fault_inject', { fault: 'PACKAGE_UNSTABLE' }).then((v) => v.accepted && mark(3));
    }
    if (['UNSTABLE', 'SLIPPING'].includes(state.payload?.status)) mark(4);
    if (state.system?.ctrl_state === 'SAFE_HOLD' && state.incident?.mission_id === m.mission_id) mark(5);
    if (state.alerts.some((a) => a.severity === 'CRITICAL' && a.mission_id === m.mission_id)) mark(6);
    if (state.incident?.resolution && state.incident.mission_id === m.mission_id) mark(7);
    if (s.has(7) && ['RECOVERY', 'ACTIVE'].includes(state.system?.ctrl_state)) mark(8);
  }, [state, running, send]);

  return { running, start, seen: seen.current, stop: () => setRunning(false) };
}

export default function FaultLab() {
  const { state, send } = useStore();
  const active = new Set(state.system?.faults || []);
  const demo = useDemo();
  const next = DEMO.findIndex((_, i) => !demo.seen.has(i));
  return (
    <div className="grid">
      <Card title="Fault Injection Lab" className="span-8" actions={<button className="btn btn-s" onClick={() => send('fault_clear', { fault: 'ALL' })} disabled={!active.size}>Clear all faults</button>}>
        <p className="muted">Each button only <em>requests</em> a fault. QNX accepts or rejects the request, the fault is simulated by Unity or by the bridge, and the reaction comes from the QNX safety rules.</p>
        <div className="faults">
          {FAULTS.map((f) => {
            const on = active.has(f.id);
            return (
              <div key={f.id} className={`fault ${on ? 'on' : ''}`}>
                <div className="fault-h"><strong>{f.title}</strong>{on && <Pill tone="warning" label="ACTIVE" />}</div>
                <div className="muted small">Simulated in: {f.where}</div>
                <p className="small">Expected: {f.expect}</p>
                {on
                  ? <button className="btn btn-s" onClick={() => send('fault_clear', { fault: f.id })}>Clear fault</button>
                  : <button className="btn btn-s btn-warn" onClick={() => send('fault_inject', { fault: f.id })}>Inject</button>}
              </div>
            );
          })}
        </div>
      </Card>
      <Card title="Guided hackathon scenario" className="span-4">
        <p className="small">Runs the main demo: a delivery to room 204 whose package becomes unstable mid-way. Recovery (step 8) is left to the judge on the Safe Recovery page.</p>
        <button className="btn btn-primary" onClick={demo.start} disabled={demo.running && next !== -1}>
          {demo.running && next !== -1 ? 'Scenario running…' : 'Run scenario'}
        </button>
        <ol className="demo">
          {DEMO.map((d, i) => (
            <li key={d} className={demo.seen.has(i) ? 'done' : i === next && demo.running ? 'cur' : ''}>
              {d}
              {i === 7 && i === next && demo.running && <> — <a href="#/recovery">go to Safe Recovery</a></>}
            </li>
          ))}
        </ol>
      </Card>
    </div>
  );
}
