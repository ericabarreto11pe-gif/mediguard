using System;

namespace MediGuard.Robot
{
    /// <summary>Robot state machine states (names identical to the QNX protocol).</summary>
    public enum RobotState
    {
        IDLE,           // at the charging dock, ready
        GO_TO_CABINET,  // navigating to the pharmacy cabinet
        PICK,           // locating (label scan) and grasping the box
        VERIFY,         // double check: label + weight measured by the gripper
        DELIVER,        // navigating to the bed while avoiding obstacles
        HANDOVER,       // patient wristband scan, then handing over the box
        RETURN,         // going back to the charging dock
        SAFE_STOP       // safety stop: everything frozen, red beacon
    }

    /// <summary>Beacon color.</summary>
    public enum BeaconMode { Green, Orange, Red }

    /// <summary>Mission request: which medication to bring to which patient.</summary>
    [Serializable]
    public class MissionRequest
    {
        public string missionId;
        public string patientId = "P-012";
        public string boxId = "MED-001";
        public string medication = "PARACETAMOL 1g";
        public string dose = "1 tab - 08:00";
        /// <summary>Origin of the request: NURSE, PATIENT, QNX...</summary>
        public string requestedBy = "NURSE";
    }

    public enum MissionResult { InProgress, Success, Aborted, Failed }

    /// <summary>Mission history entry (nurse panel).</summary>
    [Serializable]
    public class MissionRecord
    {
        public MissionRequest request;
        public DateTime startTime;
        public DateTime endTime;
        public MissionResult result = MissionResult.InProgress;
        public string detail = "";

        public TimeSpan Duration => (result == MissionResult.InProgress ? DateTime.Now : endTime) - startTime;
    }
}

namespace MediGuard.Robot
{
    public enum CheckStatus { Pending, Ok, Failed }

    /// <summary>One line of the "right patient / right drug / right dose" double verification.</summary>
    [Serializable]
    public class SafetyCheck
    {
        public string label;
        public CheckStatus status = CheckStatus.Pending;
        public string detail = "";

        public SafetyCheck(string label) { this.label = label; }
    }
}
