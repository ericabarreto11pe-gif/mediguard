using UnityEngine;

namespace MediGuard.Room
{
    /// <summary>
    /// A medicine box stored in the pharmacy cabinet.
    /// Holds the information printed on the label (read by the robot during VERIFY)
    /// and its real weight, measured by the gripper load cell.
    /// </summary>
    public class MedicineBox : MonoBehaviour
    {
        [Header("Label")]
        [Tooltip("Unique identifier / barcode of the box.")]
        public string boxId = "MED-000";
        public string medicationName = "Paracetamol 1g";
        [Tooltip("Prescribed dose, e.g. '1 tab - 08:00'.")]
        public string dose = "1 tab";
        public string patientId = "P-012";
        public string patientName = "DUPONT Martin";

        [Header("Physics")]
        [Tooltip("Box weight in grams (read by the gripper load cell).")]
        public float weightGrams = 42f;

        [Header("Storage")]
        [Tooltip("Original position in the cabinet (used to put it back after a demo).")]
        public Vector3 homePosition;
        public Quaternion homeRotation;
        public Transform homeParent;

        private void Awake()
        {
            homePosition = transform.localPosition;
            homeRotation = transform.localRotation;
            homeParent = transform.parent;
        }

        /// <summary>Puts the box back at its original place in the cabinet.</summary>
        public void ResetToShelf()
        {
            transform.SetParent(homeParent, false);
            transform.localPosition = homePosition;
            transform.localRotation = homeRotation;
        }

        public override string ToString() => $"{boxId} {medicationName} ({dose}) -> {patientName}";
    }
}
