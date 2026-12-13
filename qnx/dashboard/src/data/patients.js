/*
 * FICTIONAL patients for the demo. No real person or medical record.
 * `prescriptions` is what QNX accepts for each patient (rule M4).
 */
export const PATIENTS = [
  { id: 'P-1001', name: 'Alex Morgan', age: 67, room: '201', ward: 'Cardiology', condition: 'Post-op monitoring', acuity: 'MEDIUM', allergies: ['Penicillin'], prescriptions: ['Amiodarone 200 mg', 'Heparin 5000 IU'] },
  { id: 'P-1002', name: 'Jordan Lee', age: 45, room: '202', ward: 'Internal Medicine', condition: 'Pneumonia', acuity: 'MEDIUM', allergies: [], prescriptions: ['Ceftriaxone 1 g', 'Paracetamol 1 g'] },
  { id: 'P-1003', name: 'Sam Rivera', age: 81, room: '203', ward: 'Geriatrics', condition: 'Hip fracture', acuity: 'LOW', allergies: ['Latex'], prescriptions: ['Morphine 5 mg', 'Enoxaparin 40 mg'] },
  { id: 'P-1004', name: 'Casey Dubois', age: 58, room: '204', ward: 'Oncology', condition: 'Chemotherapy cycle 3', acuity: 'HIGH', allergies: [], prescriptions: ['Insulin glargine 20 IU', 'Ondansetron 8 mg', 'Blood sample kit'] },
  { id: 'P-1005', name: 'Taylor Nguyen', age: 34, room: '205', ward: 'Internal Medicine', condition: 'Diabetic ketoacidosis', acuity: 'HIGH', allergies: ['Sulfa drugs'], prescriptions: ['Insulin rapid 10 IU', 'Potassium chloride 20 mEq'] },
  { id: 'P-1006', name: 'Robin Okafor', age: 72, room: '206', ward: 'Cardiology', condition: 'Heart failure', acuity: 'MEDIUM', allergies: [], prescriptions: ['Furosemide 40 mg'] },
  { id: 'P-1007', name: 'Charlie Martin', age: 29, room: '207', ward: 'Surgery', condition: 'Appendectomy recovery', acuity: 'LOW', allergies: ['Ibuprofen'], prescriptions: ['Paracetamol 1 g'] },
  { id: 'P-1008', name: 'Morgan Silva', age: 63, room: '208', ward: 'Pulmonology', condition: 'COPD exacerbation', acuity: 'MEDIUM', allergies: [], prescriptions: ['Salbutamol nebule', 'Prednisolone 40 mg'] },
];

export const patientById = (id) => PATIENTS.find((p) => p.id === id);
