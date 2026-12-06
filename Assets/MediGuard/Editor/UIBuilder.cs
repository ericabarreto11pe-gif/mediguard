using MediGuard.Cameras;
using MediGuard.Core;
using MediGuard.Faults;
using MediGuard.Network;
using MediGuard.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MediGuard.EditorTools
{
    /// <summary>
    /// PHASES 3-5 — Adds the operator HUD (nurse station, robot/QNX, bedside tablet panels),
    /// the multi-view camera director, the QNX link component and the fault injector. (Vital signs simulators and bedside tablets are
    /// created per room by HospitalRoomBuilder.)
    /// The HUD widgets themselves are generated at runtime by <see cref="MediGuardHUD"/>.
    ///
    /// Menu: MediGuard > 3 - Add UI Panels
    /// </summary>
    public static class UIBuilder
    {
        [MenuItem("MediGuard/3 - Add UI Panels", priority = 3)]
        public static void BuildMenu() => Build();

        public static void Build()
        {
            var ward = GameObject.Find(HospitalRoomBuilder.WardRootName);
            if (!ward)
            {
                EditorSceneManager.OpenScene(HospitalRoomBuilder.ScenePath);
                ward = GameObject.Find(HospitalRoomBuilder.WardRootName);
            }

            // Camera director on the main camera (the "ward" view hides the ceilings)
            var cam = Camera.main;
            if (cam)
            {
                var dir = cam.GetComponent<CameraDirector>();
                if (!dir) dir = cam.gameObject.AddComponent<CameraDirector>();
                dir.ceilingLayer = LayerMask.NameToLayer(HospitalRoomBuilder.CeilingLayerName);
            }

            // QNX link (TCP client + built-in simulator), configurable in the inspector
            var sys = GameObject.Find("_Systems");
            if (!sys) sys = new GameObject("_Systems");
            var link = sys.GetComponent<QnxLink>();
            if (!link) link = sys.AddComponent<QnxLink>();
            link.host = QnxLink.DefaultHost;          // Windows PC running the QNX VM
            link.port = QnxLink.DefaultPort;
            // Audible alarms (vital signs + robot safety stop)
            if (!sys.GetComponent<AlarmSound>()) sys.AddComponent<AlarmSound>();
            // Fault injection for the jury demo (phase 5)
            if (!sys.GetComponent<FaultInjector>()) sys.AddComponent<FaultInjector>();

            // HUD root
            var old = GameObject.Find("MediGuardHUD");
            if (old) Object.DestroyImmediate(old);
            var hud = new GameObject("MediGuardHUD").AddComponent<MediGuardHUD>();
            hud.mainCamera = cam;

            var scene = ward.scene;
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log("[MediGuard] UI panels added (built at runtime when entering Play mode).");
        }
    }
}
