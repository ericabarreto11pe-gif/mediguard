using System.Collections.Generic;
using UnityEngine;

namespace MediGuard.Room
{
    /// <summary>
    /// Describes one patient room of the ward: its number, its patient, the bedside waypoint
    /// used by the robot and the camera anchors used by the camera director.
    /// All rooms register themselves so they can be looked up by patient id.
    /// </summary>
    public class RoomInfo : MonoBehaviour
    {
        public string roomNumber = "12";
        public PatientInfo patient;
        [Tooltip("Where the robot stands to serve the patient (Z axis = heading).")]
        public Transform bedside;
        [Tooltip("Hinge of the room door (opened for the robot, used by the 'person entering' fault).")]
        public Transform doorPivot;

        [Header("Camera anchors (local to the room)")]
        public Vector3 roomViewPos = new(-2.8f, 2.6f, 0.6f);
        public Vector3 roomViewTarget = new(0.4f, 0.3f, 0f);
        public Vector3 bedsideViewPos = new(1.45f, 1.55f, -0.05f);
        public Vector3 bedsideViewTarget = new(-0.3f, 0.75f, 1.45f);

        private static readonly List<RoomInfo> _all = new();
        public static IReadOnlyList<RoomInfo> All => _all;

        public string Label => "Room " + roomNumber;

        private void OnEnable() { if (!_all.Contains(this)) _all.Add(this); }
        private void OnDisable() => _all.Remove(this);

        /// <summary>Room whose bed is assigned to the given patient (null if unknown).</summary>
        public static RoomInfo ForPatient(string patientId)
        {
            foreach (var r in _all)
                if (r.patient && r.patient.patientId == patientId) return r;
            return null;
        }
    }
}
