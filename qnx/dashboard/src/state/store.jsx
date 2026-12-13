/*
 * Client-side store. It is a pure mirror of what QNX broadcasts: the UI never
 * computes a safety state itself. Requests go out through `send()`, which
 * resolves with the QNX verdict carrying the same id.
 */
import { createContext, useCallback, useContext, useEffect, useMemo, useReducer, useRef } from 'react';
import { request } from '../protocol/protocol.js';
import { SimTransport, WebSocketTransport } from '../transport/transport.js';

const HISTORY = 150; // ~30 s at 5 Hz

const initial = {
  conn: { connected: false, label: 'Not connected', kind: 'sim' },
  system: null, robot: null, payload: null,
  missions: [], alerts: [], events: [], incident: null, incidents: [],
  verdicts: [], history: { t: [], tilt: [], grip: [], slip: [], speed: [] }, trail: [],
};

function upsert(list, item, key) {
  const i = list.findIndex((x) => x[key] === item[key]);
  if (i === -1) return [item, ...list];
  const copy = list.slice(); copy[i] = item; return copy;
}

function push(arr, v) { const a = arr.length >= HISTORY ? arr.slice(1) : arr.slice(); a.push(v); return a; }

function reducer(s, a) {
  if (a.kind === 'conn') return { ...s, conn: { ...s.conn, ...a.status } };
  if (a.kind === 'reset') return { ...initial, conn: s.conn };
  if (a.kind === 'dismiss') return { ...s, verdicts: s.verdicts.filter((v) => v.id !== a.id) };
  const m = a.msg;
  switch (m.type) {
    case 'welcome':
      return { ...s, missions: m.missions || [], alerts: m.alerts || [], events: m.events || [], incident: m.incident || null, limits: m.limits };
    case 'system_state': return { ...s, system: m };
    case 'robot_state': {
      const trail = m.x != null ? (s.trail.length && Math.hypot(s.trail.at(-1)[0] - m.x, s.trail.at(-1)[1] - m.y) < 0.3 ? s.trail : [...s.trail.slice(-200), [m.x, m.y]]) : s.trail;
      return { ...s, robot: m, trail, history: { ...s.history, speed: push(s.history.speed, m.speed_mps ?? 0) } };
    }
    case 'payload_state': {
      const h = s.history;
      return { ...s, payload: m, history: { ...h, t: push(h.t, m.t_ms), tilt: push(h.tilt, m.tilt_deg ?? null), grip: push(h.grip, m.grip_force_n ?? null), slip: push(h.slip, m.slip_mm ?? null) } };
    }
    case 'mission_update': return { ...s, missions: upsert(s.missions, m.mission, 'mission_id') };
    case 'alert': return { ...s, alerts: upsert(s.alerts, m, 'alert_id') };
    case 'event': return { ...s, events: [...s.events.slice(-299), m] };
    case 'incident': {
      const inc = m.incident;
      return { ...s, incident: inc, incidents: inc ? upsert(s.incidents, inc, 'incident_id') : s.incidents };
    }
    case 'verdict': return { ...s, verdicts: [...s.verdicts.slice(-4), { ...m, rx: Date.now() }] };
    default: return s;
  }
}

const Ctx = createContext(null);

export function StoreProvider({ children }) {
  const [state, dispatch] = useReducer(reducer, initial);
  const transportRef = useRef(null);
  const pending = useRef(new Map());

  const connect = useCallback((kind, url) => {
    transportRef.current?.close();
    dispatch({ kind: 'reset' });
    const t = kind === 'ws' ? new WebSocketTransport(url) : new SimTransport();
    transportRef.current = t;
    dispatch({ kind: 'conn', status: { kind, url } });
    t.connect(
      (msg) => {
        if (msg.type === 'verdict' && pending.current.has(msg.id)) { pending.current.get(msg.id)(msg); pending.current.delete(msg.id); }
        dispatch({ msg });
      },
      (status) => dispatch({ kind: 'conn', status }),
    );
  }, []);

  useEffect(() => {
    const saved = JSON.parse(localStorage.getItem('mg.conn') || '{"kind":"sim"}');
    connect(saved.kind, saved.url);
    return () => transportRef.current?.close();
  }, [connect]);

  const send = useCallback((type, payload) => new Promise((resolve) => {
    const operator = localStorage.getItem('mg.operator') || 'Nurse on duty';
    const m = request(type, { operator, ...payload });
    pending.current.set(m.id, resolve);
    setTimeout(() => { if (pending.current.has(m.id)) { pending.current.delete(m.id); resolve({ id: m.id, accepted: false, rule: 'TIMEOUT', reason: 'No verdict from QNX within 3 s' }); } }, 3000);
    transportRef.current?.send(m);
  }), []);

  const value = useMemo(() => ({ state, send, connect, dismiss: (id) => dispatch({ kind: 'dismiss', id }) }), [state, send, connect]);
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}

export const useStore = () => useContext(Ctx);
