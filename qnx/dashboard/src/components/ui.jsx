import { useState } from 'react';
import { useStore } from '../state/store.jsx';

/* Status colours (reserved, always paired with an icon and a label). */
export const TONE = {
  good: { color: 'var(--good)', icon: '●' },
  warning: { color: 'var(--warning)', icon: '▲' },
  serious: { color: 'var(--serious)', icon: '◆' },
  critical: { color: 'var(--critical)', icon: '■' },
  info: { color: 'var(--info)', icon: '◉' },
  neutral: { color: 'var(--text-2)', icon: '○' },
};

export function toneOf(value) {
  switch (value) {
    case 'ACTIVE': case 'NORMAL': case 'SECURED': case 'COMPLETED': case 'DELIVERED': case 'SUCCESS': case true: return 'good';
    case 'WARNING': case 'UNSTABLE': case 'PAUSED': return 'warning';
    case 'SLIPPING': case 'REJECTED': case 'ABORTED': return 'serious';
    case 'SAFE_HOLD': case 'EMERGENCY_STOP': case 'CRITICAL': case 'DROPPED': case 'LOST': case 'ON_HOLD': case 'HOLD': case 'OFFLINE': case false: return 'critical';
    case 'RECOVERY': case 'IN_TRANSIT': case 'MOVING': case 'LOADING': case 'RETURNING': case 'ARRIVED': case 'VALIDATED': case 'DELIVERING': case 'INFO': return 'info';
    default: return 'neutral';
  }
}

export function Pill({ value, label, tone }) {
  const t = TONE[tone || toneOf(value)];
  return (
    <span className="pill" style={{ '--tone': t.color }}>
      <span aria-hidden="true">{t.icon}</span> {label ?? String(value ?? '—').replaceAll('_', ' ')}
    </span>
  );
}

export function Card({ title, actions, children, className = '' }) {
  return (
    <section className={`card ${className}`}>
      {(title || actions) && (
        <header className="card-h">
          <h3>{title}</h3>
          <div className="card-actions">{actions}</div>
        </header>
      )}
      <div className="card-b">{children}</div>
    </section>
  );
}

export function Stat({ label, value, unit, tone, hint }) {
  return (
    <div className="stat">
      <div className="stat-l">{label}</div>
      <div className="stat-v">
        {tone && <span style={{ color: TONE[tone].color }} aria-hidden="true">{TONE[tone].icon} </span>}
        {value}
        {unit && <span className="stat-u"> {unit}</span>}
      </div>
      {hint && <div className="stat-h">{hint}</div>}
    </div>
  );
}

export const fmtT = (ms) => {
  if (ms == null) return '—';
  const s = Math.floor(ms / 1000);
  return `${String(Math.floor(s / 60)).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}`;
};

/** Single-series sparkline with a threshold rule and hover read-out. */
export function Sparkline({ values, label, unit, threshold, thresholdLabel, min = 0, max, height = 70 }) {
  const [hover, setHover] = useState(null);
  const w = 300;
  const pts = values.map((v, i) => [i, v]).filter(([, v]) => v != null);
  const hi = max ?? Math.max(1, threshold ?? 0, ...pts.map(([, v]) => v)) * 1.1;
  const x = (i) => (i / Math.max(1, values.length - 1)) * w;
  const y = (v) => height - 4 - ((v - min) / (hi - min)) * (height - 8);
  const d = pts.map(([i, v], k) => `${k ? 'L' : 'M'}${x(i).toFixed(1)},${y(v).toFixed(1)}`).join(' ');
  const last = pts.at(-1)?.[1];
  const shown = hover != null && values[hover] != null ? values[hover] : last;
  return (
    <div className="spark">
      <div className="spark-h">
        <span>{label}{thresholdLabel && <span className="spark-lim"> · {thresholdLabel}</span>}</span>
        <strong>{shown != null ? shown.toFixed(1) : '—'} {unit}</strong>
      </div>
      <svg viewBox={`0 0 ${w} ${height}`} preserveAspectRatio="none" role="img" aria-label={`${label}, latest ${last ?? 'n/a'} ${unit}`}
        onMouseMove={(e) => { const r = e.currentTarget.getBoundingClientRect(); setHover(Math.round(((e.clientX - r.left) / r.width) * (values.length - 1))); }}
        onMouseLeave={() => setHover(null)}>
        {threshold != null && (
          <>
            <line x1="0" x2={w} y1={y(threshold)} y2={y(threshold)} className="spark-thr" />
          </>
        )}
        <path d={d} className="spark-line" vectorEffect="non-scaling-stroke" />
        {hover != null && values[hover] != null && <circle cx={x(hover)} cy={y(values[hover])} r="4" className="spark-dot" />}
      </svg>
    </div>
  );
}

export function Toasts() {
  const { state, dismiss } = useStore();
  return (
    <div className="toasts" aria-live="polite">
      {state.verdicts.filter((v) => Date.now() - v.rx < 6000).map((v) => (
        <div key={v.id} className={`toast ${v.accepted ? 'ok' : 'ko'}`} onClick={() => dismiss(v.id)}>
          <strong>{v.accepted ? '✔ QNX accepted' : '✘ QNX rejected'}</strong> <code>{v.rule}</code>
          <div>{v.reason}</div>
        </div>
      ))}
    </div>
  );
}

export function EventList({ events, limit = 50 }) {
  const list = events.slice(-limit).reverse();
  return (
    <ul className="events">
      {list.map((e) => (
        <li key={e.seq} className={`ev ev-${e.level}`}>
          <span className="ev-t">{fmtT(e.t_ms)}</span>
          <span className="ev-src">{e.src}</span>
          <span className="ev-m">{e.msg}</span>
        </li>
      ))}
      {!list.length && <li className="muted">No events yet.</li>}
    </ul>
  );
}
