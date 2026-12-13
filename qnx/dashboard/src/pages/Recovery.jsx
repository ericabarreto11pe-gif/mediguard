import { useState } from 'react';
import { useStore } from '../state/store.jsx';
import { Card, Pill, fmtT } from '../components/ui.jsx';

export default function Recovery() {
  const { state, send } = useStore();
  const sys = state.system;
  const inc = state.incident;
  const held = sys?.ctrl_state === 'SAFE_HOLD' || sys?.ctrl_state === 'EMERGENCY_STOP';
  const [confirmed, setConfirmed] = useState(false);
  const [decision, setDecision] = useState('RESUME');
  const [comment, setComment] = useState('');
  const [result, setResult] = useState(null);
  const operator = localStorage.getItem('mg.operator') || 'Nurse on duty';
  const checks = sys?.recovery?.checks || [];
  const critical = state.alerts.filter((a) => a.severity === 'CRITICAL' && !a.acked);
  const faults = sys?.faults || [];
  const p = state.payload;

  const authorise = async () => {
    const v = await send('recovery_request', { incident_id: inc?.incident_id, decision, confirmed, comment });
    setResult(v);
    if (v.accepted) setConfirmed(false);
  };

  return (
    <div className="grid">
      <Card title={inc ? `Incident ${inc.incident_id}` : 'Incident'} className="span-7" actions={inc && <Pill value={inc.closed ? 'COMPLETED' : inc.kind} label={inc.closed ? 'CLOSED' : inc.kind.replace('_', ' ')} />}>
        {!inc && <p className="muted">No incident so far. When QNX imposes SAFE_HOLD, the incident report and recovery procedure appear here.</p>}
        {inc && (
          <>
            <dl className="kv">
              <dt>Cause</dt><dd><code>{inc.rule}</code> {inc.reason}</dd>
              <dt>Opened</dt><dd>{fmtT(inc.opened_ms)}{inc.closed && <> · closed {fmtT(inc.closed_ms)}</>}</dd>
              <dt>Mission</dt><dd>{inc.mission_id ?? 'None'}</dd>
              <dt>Robot position</dt><dd>{inc.robot_at ? `${inc.robot_at[0].toFixed(1)}, ${inc.robot_at[1].toFixed(1)} m` : '—'}</dd>
              <dt>Payload at incident</dt><dd><Pill value={inc.payload_status} /></dd>
              {inc.resolution && <><dt>Resolution</dt><dd>{inc.resolution.decision} by {inc.resolution.operator}{inc.resolution.comment && ` — "${inc.resolution.comment}"`}</dd></>}
            </dl>
            <h4>Incident timeline</h4>
            <ul className="timeline">
              {inc.timeline.map((e, i) => <li key={i}><span className="ev-t">{fmtT(e.t_ms)}</span> {e.text}</li>)}
            </ul>
          </>
        )}
      </Card>

      <Card title="Safe Recovery procedure" className="span-5">
        {!held ? (
          <p className="muted">The controller is {sys?.ctrl_state ?? '—'}. Recovery is only needed after SAFE_HOLD or an emergency stop.</p>
        ) : (
          <>
            <ol className="proc">
              <li>
                <strong>Acknowledge critical alerts</strong>
                {critical.length ? critical.map((a) => (
                  <div key={a.alert_id} className="proc-row"><code>{a.code}</code> {a.title}<button className="btn btn-s" onClick={() => send('alert_ack', { alert_id: a.alert_id })}>Acknowledge</button></div>
                )) : <div className="muted small">Done.</div>}
              </li>
              <li>
                <strong>Remove the cause</strong>
                {faults.length ? <div className="proc-row">Active faults: {faults.join(', ')}<button className="btn btn-s" onClick={() => send('fault_clear', { fault: 'ALL' })}>Clear faults</button></div> : <div className="muted small">No active fault.</div>}
              </li>
              <li>
                <strong>Inspect the package</strong> <Pill value={p?.status} />
                <div className="proc-row">
                  <span className="small">Staff checked the package and put it back in the gripper.</span>
                  <button className="btn btn-s" disabled={p?.status === 'SECURED' || p?.status === 'NONE'} onClick={() => send('recovery_action', { action: 'RESECURE_PAYLOAD' })}>Re-secure payload</button>
                </div>
              </li>
              <li>
                <strong>Choose the decision</strong>
                <div className="radio">
                  <label><input type="radio" checked={decision === 'RESUME'} onChange={() => setDecision('RESUME')} /> Resume the mission</label>
                  <label><input type="radio" checked={decision === 'ABORT_RETURN'} onChange={() => setDecision('ABORT_RETURN')} /> Abort, staff takes the package, robot returns</label>
                </div>
                <input className="full" placeholder="Comment for the incident report (optional)" value={comment} onChange={(e) => setComment(e.target.value)} />
              </li>
              <li>
                <strong>Sign and request recovery</strong>
                <label className="check"><input type="checkbox" checked={confirmed} onChange={(e) => setConfirmed(e.target.checked)} /><span>I, <strong>{operator}</strong>, confirm the area is safe and the checks above were done.</span></label>
              </li>
            </ol>
            <h4>QNX recovery checks (live)</h4>
            <ul className="checks">
              {checks.map((c) => (
                <li key={c.id} className={c.ok || (c.id === 'S6' && confirmed) || (c.id === 'S5' && decision === 'ABORT_RETURN') ? 'ok' : 'ko'}>
                  <code>{c.id}</code> {c.label}
                  <div className="muted small">{c.id === 'S6' ? (confirmed ? `Will be confirmed by ${operator}` : c.detail) : c.id === 'S5' && decision === 'ABORT_RETURN' ? 'OK (mission will be aborted)' : c.detail}</div>
                </li>
              ))}
            </ul>
            <button className="btn btn-primary full" onClick={authorise}>Request recovery from QNX</button>
          </>
        )}
        {result && (
          <div className={`verdict ${result.accepted ? 'ok' : 'ko'}`}>
            {result.accepted ? '✔ Recovery authorised by QNX' : '✘ QNX refused the recovery'} <code>{result.rule}</code>
            <div className="small">{result.reason}</div>
          </div>
        )}
      </Card>
    </div>
  );
}
