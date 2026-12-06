using System.Collections.Generic;
using MediGuard.Cameras;
using MediGuard.Data;
using MediGuard.Robot;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace MediGuard.UI
{
    /// <summary>
    /// Root of the operator HUD. Builds at startup a 3-column layout:
    ///
    ///   +-----------------+------------------------------+------------------+
    ///   | NURSE STATION   |  [camera views]   3D view    | ROBOT / QNX      |
    ///   | (remote control)|                              |------------------|
    ///   |                 |                              | BEDSIDE TABLET   |
    ///   +-----------------+------------------------------+------------------+
    ///
    /// The main camera viewport is restricted to the center column so the panels never hide
    /// the 3D scene. Also tracks delivered medications for the patient records.
    /// </summary>
    public class MediGuardHUD : MonoBehaviour
    {
        [Header("Layout (reference 1920 x 1080)")]
        public float leftWidth = 420f;
        public float rightWidth = 440f;
        public float patientHeight = 400f;
        public float margin = 8f;
        [Tooltip("Height of the demo area under the 3D view (latency chart, checks, fault bar).")]
        public float bottomHeight = 236f;

        public Camera mainCamera;

        private Canvas _canvas;
        private readonly List<(CameraDirector.View view, Image bg)> _viewButtons = new();
        private MediGuardRobot _subscribed;
        private Image _autoButton;

        private void Awake()
        {
            if (!mainCamera) mainCamera = Camera.main;
            EnsureEventSystem();
            CreateBackgroundCamera();
            BuildCanvas();

            // The quick-test overlay is replaced by the real panels (keyboard shortcuts stay active)
            var demo = FindAnyObjectByType<DemoKeyboardControls>();
            if (demo) demo.showOverlay = false;
        }

        private void Start()
        {
            _subscribed = MediGuardRobot.Instance;
            if (_subscribed) _subscribed.OnMissionFinished += OnMissionFinished;
        }

        private void OnDestroy()
        {
            if (_subscribed) _subscribed.OnMissionFinished -= OnMissionFinished;
        }

        /// <summary>Marks the medication as given in the patient record after a successful mission.</summary>
        private static void OnMissionFinished(MissionRecord rec)
        {
            if (rec.result != MissionResult.Success) return;
            HospitalData.Find(rec.request.patientId)?.delivered.Add(rec.request.boxId);
        }

        // ------------------------------------------------------------------ Build

        private static void EnsureEventSystem()
        {
            if (FindAnyObjectByType<EventSystem>()) return;
            var es = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            DontDestroyOnLoad(es);
        }

        /// <summary>
        /// The main camera only renders the center column; this camera clears the whole screen
        /// first so the margins around the panels are a clean dark color.
        /// </summary>
        private void CreateBackgroundCamera()
        {
            var go = new GameObject("BackgroundCamera");
            go.transform.SetParent(transform, false);
            var cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.02f, 0.03f, 0.04f);
            cam.cullingMask = 0;
            cam.depth = (mainCamera ? mainCamera.depth : 0f) - 10f;
        }

        private void BuildCanvas()
        {
            var go = new GameObject("HUDCanvas", typeof(RectTransform));
            go.transform.SetParent(transform, false);
            _canvas = go.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 10;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            go.AddComponent<GraphicRaycaster>();

            var root = (RectTransform)go.transform;

            // Left column: nurse station
            var left = Column(root, "LeftColumn", 0f, leftWidth);
            gameObject.AddComponent<NurseStationPanel>().Build(left);

            // Right column: robot/QNX on top, patient tablet at the bottom
            var right = Column(root, "RightColumn", 1f, rightWidth);
            var robotArea = UIFactory.Rect("RobotArea", right);
            UIFactory.Stretch(robotArea, 0, 0, 0, patientHeight + margin);
            gameObject.AddComponent<RobotStatusPanel>().Build(robotArea);
            var patientArea = UIFactory.Rect("PatientArea", right);
            patientArea.anchorMin = Vector2.zero;
            patientArea.anchorMax = new Vector2(1f, 0f);
            patientArea.pivot = new Vector2(0.5f, 0f);
            patientArea.offsetMin = Vector2.zero;
            patientArea.offsetMax = new Vector2(0f, patientHeight);
            gameObject.AddComponent<PatientPanel>().Build(patientArea);

            BuildTopBar(root);

            // Demo area under the 3D view + decision banner at the top of the 3D view
            var overlay = gameObject.AddComponent<DemoOverlay>();
            var bottom = UIFactory.Rect("DemoArea", root);
            bottom.anchorMin = new Vector2(0f, 0f);
            bottom.anchorMax = new Vector2(1f, 0f);
            bottom.pivot = new Vector2(0.5f, 0f);
            bottom.offsetMin = new Vector2(leftWidth + 2 * margin, margin);
            bottom.offsetMax = new Vector2(-(rightWidth + 2 * margin), margin + bottomHeight);
            overlay.Build(bottom);
            var banner = UIFactory.Rect("BannerArea", root);
            banner.anchorMin = new Vector2(0f, 1f);
            banner.anchorMax = new Vector2(1f, 1f);
            banner.pivot = new Vector2(0.5f, 1f);
            banner.offsetMin = new Vector2(leftWidth + 2 * margin + 40f, -48f - 2 * margin - 84f);
            banner.offsetMax = new Vector2(-(rightWidth + 2 * margin + 40f), -48f - 2 * margin);
            overlay.BuildBanner(banner);
        }

        /// <summary>Full-height column anchored to the left (side = 0) or right (side = 1) edge.</summary>
        private RectTransform Column(RectTransform root, string name, float side, float width)
        {
            var col = UIFactory.Rect(name, root);
            col.anchorMin = new Vector2(side, 0f);
            col.anchorMax = new Vector2(side, 1f);
            col.pivot = new Vector2(side, 0.5f);
            col.sizeDelta = new Vector2(width, -2f * margin);
            col.anchoredPosition = new Vector2(side == 0f ? margin : -margin, 0f);
            return col;
        }

        /// <summary>Title + camera view selector at the top of the 3D view.</summary>
        private void BuildTopBar(RectTransform root)
        {
            var bar = UIFactory.Panel("TopBar", root, Pal.Bg);
            var rt = bar.rectTransform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(leftWidth + 2 * margin, -48f - margin);
            rt.offsetMax = new Vector2(-(rightWidth + 2 * margin), -margin);
            UIFactory.HLayout(bar, 6, 6, false).childAlignment = TextAnchor.MiddleLeft;

            var title = UIFactory.Label(bar.transform, "<b>MEDIGUARD</b>  <color=#8C99A6>digital twin</color>", 18, Pal.Text);
            UIFactory.Size(title, -1, -1, 1);
            var auto = UIFactory.Button(bar.transform, "AUTO", Pal.CardHi, Pal.Text, 13,
                                        () => { if (CameraDirector.Instance) CameraDirector.Instance.auto = !CameraDirector.Instance.auto; });
            UIFactory.Size(auto, -1, 70, 0);
            _autoButton = auto.GetComponent<Image>();
            foreach (var v in new[] { CameraDirector.View.Ward, CameraDirector.View.Room, CameraDirector.View.Robot, CameraDirector.View.Gripper, CameraDirector.View.Bedside })
            {
                var view = v;
                var b = UIFactory.Button(bar.transform, v.ToString().ToUpper(), Pal.CardHi, Pal.Text, 13,
                                         () => { if (CameraDirector.Instance) { CameraDirector.Instance.auto = false; CameraDirector.Instance.SetView(view); } });
                UIFactory.Size(b, -1, 84, 0);
                _viewButtons.Add((v, b.GetComponent<Image>()));
            }
        }

        // ------------------------------------------------------------------ Per frame

        private void LateUpdate()
        {
            // Restrict the 3D viewport to the center column (panels never cover the scene)
            if (mainCamera && _canvas)
            {
                float s = _canvas.scaleFactor;
                float l = (leftWidth + 2 * margin) * s / Screen.width;
                float r = (rightWidth + 2 * margin) * s / Screen.width;
                float b = (bottomHeight + 2 * margin) * s / Screen.height;
                mainCamera.rect = new Rect(l, b, Mathf.Max(0.1f, 1f - l - r), Mathf.Max(0.1f, 1f - b));
            }

            var dir = CameraDirector.Instance;
            foreach (var (view, bg) in _viewButtons)
                bg.color = dir && dir.view == view ? (dir.auto ? new Color(0.1f, 0.4f, 0.42f) : Pal.Accent) : Pal.CardHi;
            if (_autoButton) _autoButton.color = dir && dir.auto ? Pal.Orange : Pal.CardHi;
        }
    }
}
