import { useState } from 'react';
import { useStore } from '../state/store.jsx';
import { Card, Pill } from '../components/ui.jsx';
import { PATIENTS } from '../data/patients.js';
import { MissionForm } from './Missions.jsx';

export default function Patients() {
  const { state } = useStore();
  const [selected, setSelected] = useState(null);
  const p = PATIENTS.find((x) => x.id === selected);
  return (
    <div className="grid">
      <Card title="Ward patients (fictional data)" className="span-8">
        <table className="table">
          <thead><tr><th>ID</th><th>Patient</th><th>Room</th><th>Ward</th><th>Condition</th><th>Acuity</th><th>Allergies</th><th>Last delivery</th><th /></tr></thead>
          <tbody>
            {PATIENTS.map((x) => {
              const last = state.missions.find((m) => m.patient_id === x.id);
              return (
                <tr key={x.id} className={selected === x.id ? 'sel' : ''}>
                  <td><code>{x.id}</code></td>
                  <td>{x.name}<div className="muted">{x.age} y</div></td>
                  <td>{x.room}</td>
                  <td>{x.ward}</td>
                  <td>{x.condition}</td>
                  <td><Pill value={x.acuity} tone={x.acuity === 'HIGH' ? 'serious' : x.acuity === 'MEDIUM' ? 'warning' : 'neutral'} /></td>
                  <td>{x.allergies.join(', ') || <span className="muted">None known</span>}</td>
                  <td>{last ? <Pill value={last.status} /> : <span className="muted">—</span>}</td>
                  <td><button className="btn btn-s" onClick={() => setSelected(x.id)}>Deliver</button></td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </Card>
      <Card title={p ? `New delivery for ${p.name}` : 'New delivery'} className="span-4">
        <MissionForm patientId={selected} onPatient={setSelected} />
        {p && (
          <div className="note">
            <strong>Active prescription</strong>
            <ul>{p.prescriptions.map((r) => <li key={r}>{r}</li>)}</ul>
            QNX rule M4 rejects any item that is not on this list.
          </div>
        )}
      </Card>
    </div>
  );
}
