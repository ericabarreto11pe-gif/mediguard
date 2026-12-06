using UnityEngine;

namespace MediGuard.Room
{
    /// <summary>
    /// Identity of the patient lying in the bed.
    /// The wristband (braceletId) is scanned by the robot before any medication handover.
    /// </summary>
    public class PatientInfo : MonoBehaviour
    {
        public string patientId = "P-012";
        public string fullName = "DUPONT Martin";
        public string room = "Room 12";
        [Tooltip("Code printed on the identification wristband.")]
        public string braceletId = "P-012";

        [Header("Robot targets")]
        [Tooltip("Patient hand: where the robot hands over the box.")]
        public Transform handTarget;
        [Tooltip("Wristband: point aimed at by the robot scanner.")]
        public Transform bracelet;
    }
}
