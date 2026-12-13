import { useStore } from '../state/store.jsx';
import { Card, Pill, Stat, EventList, toneOf, fmtT } from '../components/ui.jsx';
import { HospitalMap } from '../components/HospitalMap.jsx';
import { MissionSteps } from './Missions.jsx';

export default function Overview() {
  const { state } = useStore();
  const { system, robot, payload, missions, alerts, events, trail } = state;
  const active = missions.find((m) => m.mission_id === system?.active_mission_id);
  const openAlerts = alerts.filter((a) => a.active);
  const done = missions.filter((m) => m.status === 'COMPLETED').length;
  return (
    <div className="grid">
      <div className="kpis span-12">
        <Stat label="Controller" value={(system?.ctrl_state ?? '—').replace('_', ' ')} tone={toneOf(system?.ctrl_state)} />
        <Stat label="Payload Guardian" value={payload?.status ?? '—'} tone={toneOf(payload?.status)} hint={payload?.rule ? `Rule ${payload.rule}` : 'All payload checks nominal'} />
        <Stat label="Robot" value={robot?.mode ?? '—'} tone={toneOf(robot?.mode)} hint={robot?.speed_mps != null ? `${robot.speed_mps.toFixed(2)} m/s · battery ${Math.round(robot.battery_pct ?? 0)} %` : ''} />
        <Stat label="Open alerts" value={openAlerts.length} tone={openAlerts.some((a) => a.severity === 'CRITICAL') ? 'critical' : openAlerts.length ? 'warning' : 'good'} hint={`${alerts.length} total this shift`} />
        <Stat label="Robot link" value={system?.links?.unity?.ok ? `${system.links.unity.latency_ms} ms` : 'LOST'} tone={system?.links?.unity?.ok ? (system.links.unity.latency_ms > 300 ? 'warning' : 'good') : 'critical'} hint="Telemetry latency Unity → QNX" />
        <Stat label="Deliveries completed" value={done} hint={`${missions.length} missions requested`} />
      </div>

      <Card title="Live floor map" className="span-8" actions={<a href="#/robot">Robot details →</a>}>
        <HospitalMap robot={robot} payload={payload} trail={trail} mission={active} system={system} />
      </Card>

      <Card title="Current mission" className="span-4" actions={<a href="#/missions">All missions →</a>}>
        {active ? (
          <>
            <div className="mission-head">
              <strong>{active.mission_id}</strong> <Pill value={active.status} />
            </div>
            <dl className="kv">
              <dt>Patient</dt><dd>{active.patient_name} · Room {active.room}</dd>
              <dt>Item</dt><dd>{active.item}</dd>
              <dt>Priority</dt><dd>{active.priority}</dd>
              <dt>Requested</dt><dd>{fmtT(active.created_ms)} by {active.requested_by}</dd>
            </dl>
            <MissionSteps mission={active} />
          </>
        ) : (
          <div className="empty">
            <p>No active mission. The robot is waiting at the pharmacy.</p>
            <a className="btn" href="#/patients">Create a delivery</a>
          </div>
        )}
      </Card>

      <Card title="Active alerts" className="span-6" actions={<a href="#/alerts">Alerts →</a>}>
        {openAlerts.length ? (
          <ul className="alist">
            {openAlerts.slice(0, 5).map((a) => (
              <li key={a.alert_id}><Pill value={a.severity} /> <strong>{a.title}</strong> <code>{a.code}</code> <span className="muted">{a.acked ? `ack by ${a.acked_by}` : 'not acknowledged'}</span></li>
            ))}
          </ul>
        ) : <p className="muted">No active alerts.</p>}
      </Card>

      <Card title="Controller event log" className="span-6">
        <EventList events={events} limit={12} />
      </Card>
    </div>
  );
}
