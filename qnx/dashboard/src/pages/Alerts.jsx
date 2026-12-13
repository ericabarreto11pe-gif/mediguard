import { useState } from 'react';
import { useStore } from '../state/store.jsx';
import { Card, Pill, EventList, fmtT } from '../components/ui.jsx';

export default function Alerts() {
  const { state, send } = useStore();
  const [filter, setFilter] = useState('open');
  const list = state.alerts.filter((a) => (filter === 'open' ? a.active || !a.acked : true));
  return (
    <div className="grid">
      <Card title="Alerts" className="span-7" actions={
        <div className="seg">
          <button className={filter === 'open' ? 'on' : ''} onClick={() => setFilter('open')}>Open</button>
          <button className={filter === 'all' ? 'on' : ''} onClick={() => setFilter('all')}>All</button>
        </div>
      }>
        <table className="table">
          <thead><tr><th>Time</th><th>Severity</th><th>Rule</th><th>Alert</th><th>Mission</th><th>State</th><th /></tr></thead>
          <tbody>
            {list.map((a) => (
              <tr key={a.alert_id}>
                <td>{fmtT(a.t_ms)}</td>
                <td><Pill value={a.severity} /></td>
                <td><code>{a.code}</code></td>
                <td><strong>{a.title}</strong><div className="muted">{a.message}</div></td>
                <td>{a.mission_id ?? '—'}</td>
                <td>{a.active ? 'Active' : 'Cleared'}{a.acked && <div className="muted">ack {a.acked_by}</div>}</td>
                <td>{!a.acked && <button className="btn btn-s" onClick={() => send('alert_ack', { alert_id: a.alert_id })}>Acknowledge</button>}</td>
              </tr>
            ))}
            {!list.length && <tr><td colSpan="7" className="muted">No alerts.</td></tr>}
          </tbody>
        </table>
      </Card>
      <Card title="Full event log (QNX, Unity, lab)" className="span-5">
        <EventList events={state.events} limit={120} />
      </Card>
    </div>
  );
}
