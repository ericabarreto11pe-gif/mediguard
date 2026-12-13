import { useState } from 'react';
import { useStore } from '../state/store.jsx';
import { Card, Pill, fmtT } from '../components/ui.jsx';
import { PATIENTS } from '../data/patients.js';
import { MISSION_ACTIVE } from '../protocol/protocol.js';

const STEPS = ['VALIDATED', 'LOADING', 'IN_TRANSIT', 'ARRIVED', 'DELIVERED', 'RETURNING', 'COMPLETED'];

export function MissionSteps({ mission }) {
  const reached = new Set(mission.history.map((h) => h.status));
  const interrupted = ['ON_HOLD', 'PAUSED', 'ABORTED'].includes(mission.status);
  return (
    <ol className="steps">
      {STEPS.map((s) => (
        <li key={s} className={`${reached.has(s) ? 'done' : ''} ${mission.status === s ? 'cur' : ''}`}>{s.replace('_', ' ')}</li>
      ))}
      {interrupted && <li className="cur bad">{mission.status.replace('_', ' ')}</li>}
    </ol>
  );
}

export function MissionForm({ patientId, onPatient }) {
  const { send } = useStore();
  const [pid, setPid] = useState(patientId || PATIENTS[3].id);
  const current = patientId ?? pid;
  const p = PATIENTS.find((x) => x.id === current);
  const [item, setItem] = useState('');
  const [priority, setPriority] = useState('URGENT');
  const [notes, setNotes] = useState('');
  const [result, setResult] = useState(null);
  const itemValue = item || p?.prescriptions[0] || '';
  const submit = async (e) => {
    e.preventDefault();
    setResult(await send('mission_create', { patient_id: current, item: itemValue, priority, notes }));
  };
  return (
    <form className="form" onSubmit={submit}>
      <label>Patient
        <select value={current} onChange={(e) => { setPid(e.target.value); onPatient?.(e.target.value); setItem(''); }}>
          {PATIENTS.map((x) => <option key={x.id} value={x.id}>{x.name} — Room {x.room}</option>)}
        </select>
      </label>
      <label>Item
        <input list="items" value={itemValue} onChange={(e) => setItem(e.target.value)} />
        <datalist id="items">{p?.prescriptions.map((r) => <option key={r} value={r} />)}</datalist>
      </label>
      <label>Priority
        <select value={priority} onChange={(e) => setPriority(e.target.value)}>
          <option>ROUTINE</option><option>URGENT</option><option>STAT</option>
        </select>
      </label>
      <label>Notes<input value={notes} onChange={(e) => setNotes(e.target.value)} placeholder="Optional" /></label>
      <button className="btn btn-primary" type="submit">Request delivery (QNX validates)</button>
      {result && (
        <div className={`verdict ${result.accepted ? 'ok' : 'ko'}`}>
          {result.accepted ? '✔' : '✘'} <code>{result.rule}</code> {result.reason}
        </div>
      )}
    </form>
  );
}

export default function Missions() {
  const { state, send } = useStore();
  const active = state.missions.filter((m) => MISSION_ACTIVE.has(m.status));
  const past = state.missions.filter((m) => !MISSION_ACTIVE.has(m.status));
  return (
    <div className="grid">
      <Card title="Mission Manager — create" className="span-4">
        <MissionForm />
        <div className="note">
          <strong>QNX validation rules</strong>
          <ul>
            <li><code>M1</code> patient and room exist</li>
            <li><code>M2</code> controller is ACTIVE</li>
            <li><code>M3</code> robot is not busy</li>
            <li><code>M4</code> item is on the patient's prescription</li>
            <li><code>M5</code> robot link healthy</li>
          </ul>
        </div>
      </Card>
      <Card title="Active mission" className="span-8">
        {active.length ? active.map((m) => (
          <div key={m.mission_id} className="mission">
            <div className="mission-head">
              <strong>{m.mission_id}</strong> <Pill value={m.status} /> <Pill value={m.priority} tone={m.priority === 'STAT' ? 'serious' : m.priority === 'URGENT' ? 'warning' : 'neutral'} />
              <span className="grow" />
              <button className="btn btn-s" onClick={() => send('mission_cancel', { mission_id: m.mission_id })}>Cancel mission</button>
            </div>
            <p>{m.item} → <strong>{m.patient_name}</strong>, room {m.room}{m.notes && <> · <em>{m.notes}</em></>}</p>
            <MissionSteps mission={m} />
            <table className="table compact">
              <thead><tr><th>Time</th><th>Status</th><th>Detail</th></tr></thead>
              <tbody>{[...m.history].reverse().map((h, i) => <tr key={i}><td>{fmtT(h.t_ms)}</td><td><Pill value={h.status} /></td><td>{h.note}</td></tr>)}</tbody>
            </table>
          </div>
        )) : <p className="muted">No active mission.</p>}
      </Card>
      <Card title="Mission history" className="span-12">
        <table className="table">
          <thead><tr><th>Mission</th><th>Patient</th><th>Room</th><th>Item</th><th>Priority</th><th>Requested</th><th>Status</th><th>Last update</th></tr></thead>
          <tbody>
            {past.map((m) => (
              <tr key={m.mission_id}>
                <td><code>{m.mission_id}</code></td><td>{m.patient_name}</td><td>{m.room}</td><td>{m.item}</td><td>{m.priority}</td>
                <td>{fmtT(m.created_ms)} · {m.requested_by}</td><td><Pill value={m.status} /></td><td>{m.history.at(-1)?.note}</td>
              </tr>
            ))}
            {!past.length && <tr><td colSpan="8" className="muted">No finished missions yet.</td></tr>}
          </tbody>
        </table>
      </Card>
    </div>
  );
}
