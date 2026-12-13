import { useEffect, useState } from 'react';
import { useStore } from './state/store.jsx';
import { Pill, Toasts, fmtT } from './components/ui.jsx';
import Overview from './pages/Overview.jsx';
import Patients from './pages/Patients.jsx';
import Robot from './pages/Robot.jsx';
import Missions from './pages/Missions.jsx';
import Alerts from './pages/Alerts.jsx';
import PayloadGuardian from './pages/PayloadGuardian.jsx';
import FaultLab from './pages/FaultLab.jsx';
import Recovery from './pages/Recovery.jsx';

const PAGES = [
  { id: 'overview', label: 'Overview', C: Overview },
  { id: 'patients', label: 'Patients', C: Patients },
  { id: 'missions', label: 'Missions', C: Missions },
  { id: 'robot', label: 'Robot', C: Robot },
  { id: 'payload', label: 'Payload Guardian', C: PayloadGuardian },
  { id: 'alerts', label: 'Alerts', C: Alerts },
  { id: 'lab', label: 'Fault Injection Lab', C: FaultLab },
  { id: 'recovery', label: 'Safe Recovery', C: Recovery },
];

function useHashRoute() {
  const get = () => (window.location.hash.replace('#/', '') || 'overview').split('?')[0];
  const [route, setRoute] = useState(get);
  useEffect(() => { const f = () => setRoute(get()); window.addEventListener('hashchange', f); return () => window.removeEventListener('hashchange', f); }, []);
  return route;
}

function SafetyBanner() {
  const { state, send } = useStore();
  const sys = state.system;
  const s = sys?.ctrl_state ?? 'STARTING';
  const held = s === 'SAFE_HOLD' || s === 'EMERGENCY_STOP';
  return (
    <div className={`banner banner-${s}`}>
      <div className="banner-state">
        <span className="banner-k">QNX safety controller</span>
        <Pill value={s} />
      </div>
      <div className="banner-msg">
        {held && <><strong>{sys.hold_rule}</strong> {sys.hold_reason} — <a href="#/recovery">open Safe Recovery</a></>}
        {s === 'WARNING' && sys.warnings.map((w) => <span key={w.code} className="banner-w"><strong>{w.code}</strong> {w.msg}</span>)}
        {s === 'RECOVERY' && <>Controlled restart in progress at reduced speed ({Math.round((sys.speed_limit ?? 0) * 100)} %).</>}
        {s === 'ACTIVE' && <>All safety checks nominal. Speed limit {Math.round((sys.speed_limit ?? 1) * 100)} %.</>}
        {s === 'STARTING' && <>Waiting for the controller self-test and the robot link…</>}
      </div>
      <div className="banner-actions">
        <button className="btn btn-hold" onClick={() => send('operator_hold')} disabled={held}>Hold robot</button>
        <button className="btn btn-estop" onClick={() => send('emergency_stop')} disabled={s === 'EMERGENCY_STOP'}>EMERGENCY STOP</button>
      </div>
    </div>
  );
}

function ConnectionControl() {
  const { state, connect } = useStore();
  const [url, setUrl] = useState(() => JSON.parse(localStorage.getItem('mg.conn') || '{}').url || 'ws://localhost:8787');
  const choose = (kind) => { localStorage.setItem('mg.conn', JSON.stringify({ kind, url })); connect(kind, url); };
  return (
    <div className="conn">
      <span className={`dot ${state.conn.connected ? 'on' : 'off'}`} aria-hidden="true" />
      <span className="conn-l" title={state.conn.label}>{state.conn.label}</span>
      <select value={state.conn.kind} onChange={(e) => choose(e.target.value)} aria-label="Data source">
        <option value="sim">Simulation</option>
        <option value="ws">Node.js bridge</option>
      </select>
      {state.conn.kind === 'ws' && (
        <input value={url} onChange={(e) => setUrl(e.target.value)} onBlur={() => choose('ws')} aria-label="Bridge URL" />
      )}
    </div>
  );
}

function Operator() {
  const [name, setName] = useState(() => localStorage.getItem('mg.operator') || 'Nurse on duty');
  return (
    <label className="operator">
      On duty
      <input value={name} onChange={(e) => { setName(e.target.value); localStorage.setItem('mg.operator', e.target.value); }} />
    </label>
  );
}

export default function App() {
  const route = useHashRoute();
  const { state } = useStore();
  const page = PAGES.find((p) => p.id === route) || PAGES[0];
  const openAlerts = state.alerts.filter((a) => a.active && !a.acked).length;
  const Page = page.C;
  return (
    <div className="app">
      <aside className="side">
        <div className="brand">
          <div className="logo" aria-hidden="true">✚</div>
          <div>
            <div className="brand-n">MediGuard</div>
            <div className="brand-s">Command Center</div>
          </div>
        </div>
        <nav>
          {PAGES.map((p) => (
            <a key={p.id} href={`#/${p.id}`} className={p.id === page.id ? 'active' : ''}>
              {p.label}
              {p.id === 'alerts' && openAlerts > 0 && <span className="badge">{openAlerts}</span>}
              {p.id === 'recovery' && state.system?.incident_id && <span className="badge">!</span>}
            </a>
          ))}
        </nav>
        <div className="side-foot">
          <div>Uptime {fmtT(state.system?.uptime_ms)}</div>
          <div className="muted">QNX decides. The dashboard only displays and requests.</div>
        </div>
      </aside>
      <main>
        <header className="top">
          <h1>{page.label}</h1>
          <div className="top-r"><Operator /><ConnectionControl /></div>
        </header>
        <SafetyBanner />
        <div className="page"><Page /></div>
      </main>
      <Toasts />
    </div>
  );
}
