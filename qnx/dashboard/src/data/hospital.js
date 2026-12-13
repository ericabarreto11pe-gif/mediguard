/*
 * Fictional hospital floor (2nd floor, Internal Medicine) used by the simulator
 * and the map. Coordinates are in metres; origin bottom-left. Unity uses the
 * same coordinates (1 Unity unit = 1 m) so the digital twin lines up.
 */

export const FLOOR = { width: 40, height: 20, corridorY: 10 };

export const PHARMACY = { id: 'PHARMACY', label: 'Pharmacy', x: 4, y: 10, door: [4, 10] };

const top = (id, x) => ({ id, label: `Room ${id}`, x, y: 16.5, door: [x, 13] });
const bottom = (id, x) => ({ id, label: `Room ${id}`, x, y: 3.5, door: [x, 7] });

export const ROOMS = [
  top('201', 11), top('202', 18), top('203', 25), top('204', 32),
  bottom('205', 11), bottom('206', 18), bottom('207', 25), bottom('208', 32),
];

export const roomById = (id) => ROOMS.find((r) => r.id === id);

/** Path from the pharmacy to a room: along the corridor, then through the door. */
export function pathToRoom(roomId) {
  const r = roomById(roomId);
  if (!r) return null;
  return [[r.x, FLOOR.corridorY], r.door, [r.x, r.y]];
}

/** Return path from wherever the robot is to the pharmacy. */
export function pathToPharmacy(x, y) {
  const p = [];
  if (Math.abs(y - FLOOR.corridorY) > 0.2) p.push([x, FLOOR.corridorY]);
  p.push([PHARMACY.x, PHARMACY.y]);
  return p;
}
