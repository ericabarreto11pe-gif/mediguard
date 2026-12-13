import { FLOOR, PHARMACY, ROOMS } from '../data/hospital.js';
import { toneOf, TONE } from './ui.jsx';

/** Top view of the fictional floor. 1 unit = 1 m, y axis up (like Unity). */
export function HospitalMap({ robot, payload, trail = [], mission, system, height = 320 }) {
  const S = 20; // px per metre
  const W = FLOOR.width * S, H = FLOOR.height * S;
  const X = (x) => x * S;
  const Y = (y) => H - y * S;
  const ctrl = system?.ctrl_state;
  const held = ctrl === 'SAFE_HOLD' || ctrl === 'EMERGENCY_STOP';
  const robotTone = TONE[toneOf(robot?.online === false ? 'OFFLINE' : held ? 'SAFE_HOLD' : ctrl === 'WARNING' ? 'WARNING' : 'ACTIVE')];
  const dest = mission ? ROOMS.find((r) => r.id === mission.room) : null;

  return (
    <svg className="map" viewBox={`0 0 ${W} ${H}`} style={{ maxHeight: height }} role="img" aria-label="Hospital floor map with robot position">
      <rect x="0" y="0" width={W} height={H} className="map-floor" />
      {/* corridor */}
      <rect x={X(1)} y={Y(13)} width={X(37)} height={6 * S} className="map-corridor" />
      <text x={X(20)} y={Y(9.3)} className="map-label dim" textAnchor="middle">Main corridor</text>
      {ROOMS.map((r) => {
        const top = r.y > FLOOR.corridorY;
        const isDest = dest?.id === r.id;
        return (
          <g key={r.id}>
            <rect x={X(r.x - 3)} y={top ? Y(19.5) : Y(6.5)} width={6 * S} height={6 * S} className={`map-room ${isDest ? 'dest' : ''}`} />
            <rect x={X(r.x - 0.8)} y={top ? Y(13.4) : Y(7)} width={1.6 * S} height={0.4 * S} className="map-door" />
            <text x={X(r.x)} y={top ? Y(18.3) : Y(1.2)} className="map-label" textAnchor="middle">{r.id}</text>
          </g>
        );
      })}
      <rect x={X(0.5)} y={Y(13)} width={5 * S} height={6 * S} className="map-pharmacy" />
      <text x={X(3)} y={Y(13.8)} className="map-label" textAnchor="middle">{PHARMACY.label}</text>

      {trail.length > 1 && <polyline points={trail.map(([x, y]) => `${X(x)},${Y(y)}`).join(' ')} className="map-trail" />}

      {payload?.on_ground && payload.x != null && (
        <g transform={`translate(${X(payload.x)},${Y(payload.y)})`}>
          <rect x="-7" y="-7" width="14" height="14" className="map-box dropped" />
          <text y="-12" textAnchor="middle" className="map-label crit">Package on floor</text>
        </g>
      )}

      {robot?.x != null && (
        <g transform={`translate(${X(robot.x)},${Y(robot.y)}) rotate(${-(robot.heading_deg || 0)})`}>
          {held && <circle r="22" className="map-halo" style={{ stroke: robotTone.color }} />}
          <rect x="-11" y="-9" width="22" height="18" rx="4" style={{ fill: robotTone.color }} className="map-robot" />
          <polygon points="11,-5 17,0 11,5" style={{ fill: robotTone.color }} />
          {payload?.attached && <rect x="-5" y="-5" width="10" height="10" className={`map-box ${payload.status === 'SECURED' ? '' : 'unstable'}`} />}
        </g>
      )}
    </svg>
  );
}
