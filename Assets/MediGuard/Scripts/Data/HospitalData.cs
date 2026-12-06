using System.Collections.Generic;

namespace MediGuard.Data
{
    /// <summary>One prescribed medication (matches a box in the pharmacy cabinet).</summary>
    public class Prescription
    {
        public string boxId;
        public string medication;
        public string dose;
        public string time;

        public Prescription(string boxId, string medication, string dose, string time)
        {
            this.boxId = boxId; this.medication = medication; this.dose = dose; this.time = time;
        }
    }

    /// <summary>A patient of the ward with their prescriptions.</summary>
    public class PatientRecord
    {
        public string id;
        public string name;
        public string room;
        public List<Prescription> prescriptions = new();
        /// <summary>Box ids already delivered during this session.</summary>
        public HashSet<string> delivered = new();

        /// <summary>Next medication not delivered yet (null if everything was given).</summary>
        public Prescription NextPrescription
        {
            get
            {
                foreach (var p in prescriptions)
                    if (!delivered.Contains(p.boxId)) return p;
                return null;
            }
        }
    }

    /// <summary>
    /// Static ward data used by the UI (patients, prescriptions).
    /// The doses must match the labels of the boxes created by HospitalRoomBuilder,
    /// otherwise the robot VERIFY step rejects the box.
    /// </summary>
    public static class HospitalData
    {
        public static readonly List<PatientRecord> Patients = new()
        {
            new PatientRecord
            {
                id = "P-012", name = "DUPONT Martin", room = "Room 12",
                prescriptions =
                {
                    new Prescription("MED-001", "PARACETAMOL 1g",  "1 tab - 08:00", "08:00"),
                    new Prescription("MED-005", "IBUPROFEN 400mg", "1 tab - 20:00", "20:00"),
                }
            },
            new PatientRecord
            {
                id = "P-014", name = "MOREAU Claire", room = "Room 14",
                prescriptions =
                {
                    new Prescription("MED-002", "AMOXICILLIN 500mg", "1 cap - 12:00", "12:00"),
                    new Prescription("MED-004", "PARACETAMOL 500mg", "2 tab - 14:00", "14:00"),
                }
            },
            new PatientRecord
            {
                id = "P-015", name = "BENALI Ahmed", room = "Room 15",
                prescriptions =
                {
                    new Prescription("MED-006", "RAPID INSULIN",   "6 IU - 12:00",  "12:00"),
                    new Prescription("MED-003", "METFORMIN 850mg", "1 tab - 19:00", "19:00"),
                }
            },
        };

        public static PatientRecord Find(string patientId) => Patients.Find(p => p.id == patientId);

        // Delivered flags must not leak between Play sessions when domain reload is disabled.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            foreach (var p in Patients) p.delivered.Clear();
        }
    }
}
