import { useStore } from '../state/store.jsx';
import { Card, Pill, Stat, Sparkline, toneOf } from '../components/ui.jsx';
import { HospitalMap } from '../components/HospitalMap.jsx';

export default function Robot() {
  const { state } = useStore();
  const { robot, payload, system, trail, missions, history } = state;
  const mission = missions.find((m) => m.mission_id === system?.active_mission_id);
  const link = system?.links?.unity;
  return (
    <div className="grid">
      <Card title="Digital twin — Unity 6 robot on the 2nd floor" className="span-8">
        <HospitalMap robot={robot} payload={payload} trail={trail} mission={mission} system={system} height={460} />
        <p className="muted small">Same coordinates as the Unity scene: 1 unit = 1 m, pharmacy at (4, 10), corridor at y = 10.</p>
      </Card>
      <div className="span-4 stack">
        <Card title="Telemetry">
          <div className="kpis two">
            <Stat label="Mode" value={robot?.mode ?? '—'} tone={toneOf(robot?.mode)} />
            <Stat label="Speed" value={robot?.speed_mps?.toFixed(2) ?? '—'} unit="m/s" hint={`Limit set by QNX: ${Math.round((robot?.speed_limit ?? 0) * 100)} %`} />
            <Stat label="Position" value={robot?.x != null ? `${robot.x.toFixed(1)}, ${robot.y.toFixed(1)}` : '—'} unit="m" />
            <Stat label="Battery" value={robot?.battery_pct != null ? Math.round(robot.battery_pct) : '—'} unit="%" />
            <Stat label="Gripper" value={robot?.gripper ?? '—'} />
            <Stat label="Arm" value={robot?.arm ?? '—'} />
          </div>
          <Sparkline values={history.speed} label="Speed" unit="m/s" min={0} max={1.4} />
        </Card>
        <Card title="Links and watchdogs">
          <table className="table compact">
            <tbody>
              <tr><td>Unity → QNX telemetry</td><td><Pill value={!!link?.ok} label={link?.ok ? 'OK' : 'LOST'} /></td><td>{link?.age_ms ?? '—'} ms ago</td></tr>
              <tr><td>Link latency</td><td><Pill tone={link?.latency_ms > 300 ? 'warning' : 'good'} label={link?.latency_ms > 300 ? 'HIGH' : 'OK'} /></td><td>{link?.latency_ms ?? '—'} ms</td></tr>
              <tr><td>QNX link watchdog (C1)</td><td colSpan="2">SAFE_HOLD if silent &gt; 500 ms</td></tr>
              <tr><td>Robot local watchdog</td><td><Pill value={!robot?.local_watchdog} label={robot?.local_watchdog ? 'TRIPPED' : 'ARMED'} /></td><td>Freezes if QNX silent &gt; 250 ms</td></tr>
            </tbody>
          </table>
        </Card>
      </div>
    </div>
  );
}
