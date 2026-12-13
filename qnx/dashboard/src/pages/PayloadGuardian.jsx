import { useStore } from '../state/store.jsx';
import { Card, Pill, Sparkline, TONE } from '../components/ui.jsx';

const LEVELS = [
  { sev: 'NORMAL', tone: 'good', states: ['SECURED'], title: 'NORMAL — package secured', reaction: 'Mission continues at nominal speed.' },
  { sev: 'WARNING', tone: 'warning', states: ['UNSTABLE'], title: 'WARNING — package unstable', reaction: 'QNX limits speed to 40 % and raises an alert. Escalates if the package starts to slip.' },
  { sev: 'CRITICAL', tone: 'critical', states: ['SLIPPING', 'DROPPED', 'LOST'], title: 'CRITICAL — slipping, dropped or lost', reaction: 'QNX imposes SAFE_HOLD, freezes drive, arm and gripper, opens an incident and requires human authorisation to restart.' },
];

const RULES = [
  ['P1', 'Tilt > 12° or grip force < 28 N', 'UNSTABLE', 'WARNING · speed 40 %'],
  ['P2', 'Package slip > 10 mm in the gripper', 'SLIPPING', 'SAFE_HOLD before it falls'],
  ['P3', 'Not attached and touching the floor', 'DROPPED', 'SAFE_HOLD · human intervention'],
  ['P4', 'Package not detected for > 1 s during a mission', 'LOST', 'SAFE_HOLD · locate package'],
  ['P5', 'Payload sensors frozen for > 1 s', '(unknown)', 'SAFE_HOLD · treat as unsafe'],
];

export default function PayloadGuardian() {
  const { state } = useStore();
  const p = state.payload;
  const h = state.history;
  return (
    <div className="grid">
      <Card title="Payload Guardian — live classification by QNX" className="span-12">
        <div className="levels">
          {LEVELS.map((l) => {
            const on = p && l.states.includes(p.status);
            return (
              <div key={l.sev} className={`level ${on ? 'on' : ''}`} style={{ '--tone': TONE[l.tone].color }}>
                <div className="level-h"><span aria-hidden="true">{TONE[l.tone].icon}</span> {l.title}</div>
                <div className="level-s">{l.states.join(' · ')}</div>
                <p>{l.reaction}</p>
                {on && <div className="level-now">CURRENT: {p.status}{p.rule ? ` (${p.rule})` : ''}</div>}
              </div>
            );
          })}
        </div>
        {p?.status === 'NONE' && <p className="muted">The robot carries no package. Start a mission to arm the Payload Guardian.</p>}
        {p && !p.sensor_ok && <p className="crit">Payload sensors are frozen: readings below are not fresh.</p>}
      </Card>
      <Card title="Raw sensor facts from Unity" className="span-8">
        <div className="sparks">
          <Sparkline values={h.tilt} label="Package tilt" unit="°" threshold={12} thresholdLabel="P1 limit 12°" min={0} max={30} />
          <Sparkline values={h.grip} label="Grip force" unit="N" threshold={28} thresholdLabel="P1 minimum 28 N" min={0} max={45} />
          <Sparkline values={h.slip} label="Slip in gripper" unit="mm" threshold={10} thresholdLabel="P2 limit 10 mm" min={0} max={35} />
        </div>
        <div className="facts">
          <Pill value={!!p?.attached} label={p?.attached ? 'Attached' : 'Not attached'} />
          <Pill value={!!p?.detected} label={p?.detected ? 'Detected on robot' : 'Not detected'} />
          <Pill value={!p?.on_ground} label={p?.on_ground ? 'On the floor' : 'Not on floor'} />
          <Pill value={!!p?.sensor_ok} label={p?.sensor_ok ? 'Sensors fresh' : 'Sensors stale'} />
        </div>
        <p className="muted small">Unity only reports facts (attachment, tilt, grip force, slip, floor contact). The classification and the reaction are decided by QNX.</p>
      </Card>
      <Card title="Detection rules (QNX)" className="span-4">
        <table className="table compact">
          <thead><tr><th>Rule</th><th>Condition</th><th>Status</th><th>Reaction</th></tr></thead>
          <tbody>{RULES.map(([r, c, s, re]) => <tr key={r} className={p?.rule === r ? 'sel' : ''}><td><code>{r}</code></td><td>{c}</td><td>{s}</td><td>{re}</td></tr>)}</tbody>
        </table>
      </Card>
    </div>
  );
}
