using UnityEngine;

namespace MediGuard.UI
{
    /// <summary>
    /// Patient currently selected at the nurse station. The bedside tablet panel and the
    /// "room" / "bedside" camera views follow this selection when the robot is idle.
    /// </summary>
    public static class HudSelection
    {
        public static string PatientId = "P-012";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => PatientId = "P-012";
    }
}
