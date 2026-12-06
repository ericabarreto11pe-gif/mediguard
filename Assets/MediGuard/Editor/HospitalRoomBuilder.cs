using System.Collections.Generic;
using MediGuard.Core;
using MediGuard.Room;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using static MediGuard.EditorTools.MGBuild;

namespace MediGuard.EditorTools
{
    /// <summary>
    /// PHASE 1 — Generates the "HospitalRoom" scene: a hospital ward built from primitives.
    ///
    ///   +----------+----------+----------+
    ///   | ROOM 12  | ROOM 14  | ROOM 15  |      each room 6 x 5 m, bed head against the north wall
    ///   |  window W|  window N|  window N|
    ///   +---door---+---door---+---door---+
    ///   | dock     pharmacy      corridor|      corridor 2 m wide along the south side
    ///   +--------------------------------+
    ///
    /// World frame (1 unit = 1 m): room 12 interior X in [-3, 3], Z in [-2.5, 2.5];
    /// rooms are repeated every 6.1 m along +X; corridor interior Z in [-4.6, -2.6].
    ///
    /// Menu: MediGuard > 1 - Build Hospital Ward
    /// </summary>
    public static class HospitalRoomBuilder
    {
        public const string ScenePath = Root + "/Scenes/HospitalRoom.unity";
        public const string WardRootName = "HospitalWard";
        public const string CeilingLayerName = "Ceiling";

        const float W = 6f, D = 5f, H = 2.8f, T = 0.1f;   // room width, depth, height, wall thickness
        public const float RoomSpacing = W + T;           // rooms share their side walls
        const float CorrNorth = -D / 2 - T;               // -2.6 : corridor side of the room walls
        const float CorrSouth = CorrNorth - 2.0f;         // -4.6 : corridor south wall
        const float WardWest = -W / 2, WardEast = -W / 2 + 3 * RoomSpacing - T;   // -3 .. 15.2

        /// <summary>Description of one patient room.</summary>
        public class RoomSpec
        {
            public string number;
            public float originX;
            public bool westWindow;     // true: window on the west wall (end room), false: on the north wall
            public string patientId, patientName;
            public Color hair, skin, gown;
            public bool longHair;
            public float hr, spo2, sys, dia, temp, seed;
        }

        public static readonly RoomSpec[] Rooms =
        {
            new() { number = "12", originX = 0f, westWindow = true, patientId = "P-012", patientName = "DUPONT Martin",
                    hair = new Color(0.45f, 0.42f, 0.40f), skin = new Color(0.93f, 0.76f, 0.64f), gown = new Color(0.62f, 0.80f, 0.72f),
                    hr = 72, spo2 = 98, sys = 120, dia = 80, temp = 36.8f, seed = 0f },
            new() { number = "14", originX = RoomSpacing, patientId = "P-014", patientName = "MOREAU Claire",
                    hair = new Color(0.55f, 0.33f, 0.18f), skin = new Color(0.96f, 0.80f, 0.70f), gown = new Color(0.70f, 0.74f, 0.90f),
                    longHair = true, hr = 80, spo2 = 97, sys = 112, dia = 72, temp = 37.1f, seed = 37f },
            new() { number = "15", originX = 2 * RoomSpacing, patientId = "P-015", patientName = "BENALI Ahmed",
                    hair = new Color(0.12f, 0.10f, 0.09f), skin = new Color(0.72f, 0.52f, 0.38f), gown = new Color(0.62f, 0.80f, 0.72f),
                    hr = 68, spo2 = 96, sys = 138, dia = 86, temp = 36.6f, seed = 91f },
        };

        // Shared materials
        static Material mWall, mFloor, mCeiling, mSkirting, mAccent, mWhite, mMetal, mDarkMetal, mWood,
                        mGlass, mSky, mMattress, mSheet, mBlanket, mSkin, mPlastic,
                        mScreen, mPanelLight, mLabel, mBlack, mRubber, mGreenLed, mDockYellow;
        static int _ceilingLayer;
        static readonly List<GameObject> _ceilingObjects = new();

        // Demo data: (id, medication, dose, patient id, patient name, color, weight g)
        public static readonly (string id, string med, string dose, string pid, string pname, Color col, float g)[] Boxes =
        {
            ("MED-001", "PARACETAMOL 1g",     "1 tab - 08:00",  "P-012", "DUPONT Martin",  new Color(0.15f, 0.45f, 0.85f), 42f),
            ("MED-002", "AMOXICILLIN 500mg",  "1 cap - 12:00",  "P-014", "MOREAU Claire",  new Color(0.20f, 0.65f, 0.35f), 55f),
            ("MED-003", "METFORMIN 850mg",    "1 tab - 19:00",  "P-015", "BENALI Ahmed",   new Color(0.95f, 0.55f, 0.10f), 61f),
            ("MED-004", "PARACETAMOL 500mg",  "2 tab - 14:00",  "P-014", "MOREAU Claire",  new Color(0.35f, 0.60f, 0.95f), 38f),
            ("MED-005", "IBUPROFEN 400mg",    "1 tab - 20:00",  "P-012", "DUPONT Martin",  new Color(0.85f, 0.20f, 0.20f), 47f),
            ("MED-006", "RAPID INSULIN",      "6 IU - 12:00",   "P-015", "BENALI Ahmed",   new Color(0.55f, 0.30f, 0.75f), 70f),
        };

        [MenuItem("MediGuard/1 - Build Hospital Ward", priority = 1)]
        public static void BuildMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Build();
        }

        /// <summary>Builds the complete scene and saves it (callable from other tools).</summary>
        public static void Build()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            CreateMaterials();
            _ceilingLayer = EnsureLayer(CeilingLayerName);
            _ceilingObjects.Clear();

            var ward = new GameObject(WardRootName).transform;
            for (int i = 0; i < Rooms.Length; i++) BuildRoom(ward, Rooms[i], i == 0);
            BuildCorridor(ward);
            BuildPharmacy(ward);
            BuildRobotDock(ward);
            BuildLighting(ward);
            BuildCamera();

            // Ceilings go to a dedicated layer so the "ward" overview camera can see through them
            foreach (var go in _ceilingObjects) go.layer = _ceilingLayer;

            var sys = new GameObject("_Systems");
            sys.AddComponent<Text3DFontBinder>().textMaterial = TextMaterial;

            EnsureFolder(Root + "/Scenes");
            EditorSceneManager.SaveScene(scene, ScenePath);
            AddSceneToBuild(ScenePath);
            AssetDatabase.SaveAssets();
            Debug.Log("[MediGuard] Hospital ward generated: " + ScenePath);
        }

        // ================================================================== Materials

        static void CreateMaterials()
        {
            mWall       = Mat("Wall",        new Color(0.90f, 0.93f, 0.90f), 0.15f);
            mFloor      = Mat("Floor",       Color.white, 0.55f, 0f, null, FloorTileTexture(), new Vector2(12, 10));
            mCeiling    = Mat("Ceiling",     new Color(0.97f, 0.97f, 0.97f), 0.05f);
            mSkirting   = Mat("Skirting",    new Color(0.30f, 0.38f, 0.40f), 0.3f);
            mAccent     = Mat("Accent",      new Color(0.18f, 0.60f, 0.62f), 0.35f);
            mWhite      = Mat("WhitePaint",  new Color(0.95f, 0.95f, 0.95f), 0.45f);
            mMetal      = Mat("Metal",       new Color(0.80f, 0.82f, 0.85f), 0.75f, 0.9f);
            mDarkMetal  = Mat("DarkMetal",   new Color(0.25f, 0.27f, 0.30f), 0.6f, 0.8f);
            mWood       = Mat("Wood",        new Color(0.72f, 0.55f, 0.38f), 0.35f);
            mGlass      = Mat("Glass",       new Color(0.75f, 0.88f, 0.95f, 0.18f), 0.95f);
            mSky        = Unlit("Sky",       new Color(0.72f, 0.86f, 1.00f));
            mMattress   = Mat("Mattress",    new Color(0.55f, 0.70f, 0.80f), 0.2f);
            mSheet      = Mat("Sheet",       new Color(0.96f, 0.97f, 0.98f), 0.1f);
            mBlanket    = Mat("Blanket",     new Color(0.55f, 0.75f, 0.90f), 0.1f);
            mSkin       = Mat("Skin",        new Color(0.93f, 0.76f, 0.64f), 0.3f);
            mPlastic    = Mat("PlasticGrey", new Color(0.70f, 0.72f, 0.74f), 0.5f);
            mScreen     = Mat("Screen",      new Color(0.02f, 0.03f, 0.04f), 0.9f, 0f, new Color(0.01f, 0.02f, 0.03f));
            mPanelLight = Mat("CeilingPanel",Color.white, 0.2f, 0f, new Color(2.2f, 2.1f, 1.9f));
            mLabel      = Mat("LabelPaper",  new Color(0.98f, 0.98f, 0.96f), 0.2f);
            mBlack      = Mat("Black",       new Color(0.05f, 0.05f, 0.05f), 0.5f);
            mRubber     = Mat("Rubber",      new Color(0.12f, 0.12f, 0.13f), 0.25f);
            mGreenLed   = Mat("LedGreen",    new Color(0.2f, 1f, 0.3f), 0.8f, 0f, new Color(0.3f, 3f, 0.5f));
            mDockYellow = Mat("DockYellow",  new Color(0.95f, 0.78f, 0.10f), 0.3f);
        }

        // ================================================================== Room

        static void BuildRoom(Transform ward, RoomSpec spec, bool westEnd)
        {
            var room = Group("Room_" + spec.number, ward, new Vector3(spec.originX, 0, 0));
            var info = room.gameObject.AddComponent<RoomInfo>();
            info.roomNumber = spec.number;

            BuildShell(room, spec, westEnd);
            info.doorPivot = BuildDoor(room, spec);
            if (spec.westWindow) BuildWindow(room, new Vector3(-W / 2, 0, 0.5f), new Vector3(0, 0, 0), 1.6f);
            else BuildWindow(room, new Vector3(1.9f, 0, D / 2), new Vector3(0, 90, 0), 1.2f);
            info.patient = BuildBedAndPatient(room, spec);
            BuildIVPole(room);
            BuildVitalsMonitor(room, spec);
            BuildNightstand(room);
            BuildBedsideTablet(room, spec);
            BuildFurniture(room, spec);
            BuildRoomLights(room, spec.number == "12");

            info.bedside = Group("WP_Bedside", room, new Vector3(0.42f, 0, 1.2f), new Vector3(0, -90, 0));  // facing the patient
        }

        // ------------------------------------------------------------------ Walls, floor, ceiling

        static void BuildShell(Transform room, RoomSpec spec, bool westEnd)
        {
            var shell = Group("Shell", room, Vector3.zero);
            float hw = W / 2, hd = D / 2;

            Box("Floor", shell, new Vector3(0, -T / 2, 0), new Vector3(W + 2 * T, T, D + 2 * T), mFloor);
            _ceilingObjects.Add(Box("Ceiling", shell, new Vector3(0, H + T / 2, 0), new Vector3(W + 2 * T, T, D + 2 * T), mCeiling));

            // East wall (shared with the next room); the west wall only exists for the end room
            Box("Wall_East", shell, new Vector3(hw + T / 2, H / 2, 0), new Vector3(T, H, D + 2 * T), mWall);

            // North wall: solid, or with a window opening x in [1.3, 2.5], y in [0.9, 2.2]
            float zN = hd + T / 2;
            if (spec.westWindow)
                Box("Wall_North", shell, new Vector3(0, H / 2, zN), new Vector3(W + 2 * T, H, T), mWall);
            else
            {
                Box("Wall_North_L",   shell, new Vector3((-hw - T + 1.3f) / 2, H / 2, zN), new Vector3(1.3f + hw + T, H, T), mWall);
                Box("Wall_North_R",   shell, new Vector3((2.5f + hw + T) / 2, H / 2, zN),  new Vector3(hw + T - 2.5f, H, T), mWall);
                Box("Wall_North_Bot", shell, new Vector3(1.9f, 0.45f, zN),                 new Vector3(1.2f, 0.9f, T), mWall);
                Box("Wall_North_Top", shell, new Vector3(1.9f, (2.2f + H) / 2, zN),        new Vector3(1.2f, H - 2.2f, T), mWall);
            }

            // South wall (corridor side): door opening x in [1.2, 2.2], height 2.1
            float zS = -hd - T / 2;
            Box("Wall_South_L",   shell, new Vector3((-hw - T + 1.2f) / 2, H / 2, zS), new Vector3(1.2f + hw + T, H, T), mWall);
            Box("Wall_South_R",   shell, new Vector3((2.2f + hw + T) / 2, H / 2, zS),  new Vector3(hw + T - 2.2f, H, T), mWall);
            Box("Wall_South_Top", shell, new Vector3(1.7f, (2.1f + H) / 2, zS),        new Vector3(1.0f, H - 2.1f, T), mWall);

            // West wall of the end room: window opening z in [-0.3, 1.3], y in [0.9, 2.2]
            if (westEnd)
            {
                float xW = -hw - T / 2;
                if (spec.westWindow)
                {
                    Box("Wall_West_S",   shell, new Vector3(xW, H / 2, (-hd - T - 0.3f) / 2), new Vector3(T, H, hd + T - 0.3f), mWall);
                    Box("Wall_West_N",   shell, new Vector3(xW, H / 2, (1.3f + hd + T) / 2),  new Vector3(T, H, hd + T - 1.3f), mWall);
                    Box("Wall_West_Bot", shell, new Vector3(xW, 0.45f, 0.5f),                 new Vector3(T, 0.9f, 1.6f), mWall);
                    Box("Wall_West_Top", shell, new Vector3(xW, (2.2f + H) / 2, 0.5f),        new Vector3(T, H - 2.2f, 1.6f), mWall);
                }
                else Box("Wall_West", shell, new Vector3(xW, H / 2, 0), new Vector3(T, H, D + 2 * T), mWall);
            }

            // Skirting boards and teal protection rail on the inner faces
            var trim = Group("Trims", shell, Vector3.zero);
            if (spec.westWindow)
                Run(trim, "N", new Vector3(-hw, 0, hd - 0.015f), new Vector3(hw, 0, hd - 0.015f), true);
            else
            {
                Run(trim, "N1", new Vector3(-hw, 0, hd - 0.015f), new Vector3(1.25f, 0, hd - 0.015f), true);
                Run(trim, "N2", new Vector3(1.25f, 0, hd - 0.015f), new Vector3(2.55f, 0, hd - 0.015f), false);
                Run(trim, "N3", new Vector3(2.55f, 0, hd - 0.015f), new Vector3(hw, 0, hd - 0.015f), true);
            }
            Run(trim, "E",  new Vector3(hw - 0.015f, 0, -hd), new Vector3(hw - 0.015f, 0, hd), true);
            Run(trim, "SL", new Vector3(-hw, 0, -hd + 0.015f), new Vector3(1.15f, 0, -hd + 0.015f), true);
            Run(trim, "SR", new Vector3(2.25f, 0, -hd + 0.015f), new Vector3(hw, 0, -hd + 0.015f), true);
            if (spec.westWindow)
            {
                Run(trim, "WS", new Vector3(-hw + 0.015f, 0, -hd), new Vector3(-hw + 0.015f, 0, -0.3f), true);
                Run(trim, "WN", new Vector3(-hw + 0.015f, 0, 1.3f), new Vector3(-hw + 0.015f, 0, hd), true);
            }
            else Run(trim, "W", new Vector3(-hw + 0.015f, 0, -hd), new Vector3(-hw + 0.015f, 0, hd), true);
        }

        /// <summary>Skirting board (and optional protection rail) along a wall segment from a to b.</summary>
        static void Run(Transform parent, string n, Vector3 a, Vector3 b, bool rail)
        {
            var mid = (a + b) / 2; float len = Vector3.Distance(a, b);
            bool alongX = Mathf.Abs(b.x - a.x) > 0.01f;
            Vector3 Sz(float h, float t) => alongX ? new Vector3(len, h, t) : new Vector3(t, h, len);
            Box(n + "_Skirt", parent, mid + Vector3.up * 0.06f, Sz(0.12f, 0.03f), mSkirting, default, false);
            if (rail) Box(n + "_Rail", parent, mid + Vector3.up * 0.95f, Sz(0.10f, 0.035f), mAccent, default, false);
        }

        // ------------------------------------------------------------------ Door

        /// <summary>Door frame + leaf (kept open so the robot can go in). Returns the hinge pivot.</summary>
        static Transform BuildDoor(Transform room, RoomSpec spec)
        {
            var door = Group("Door", room, new Vector3(1.7f, 0, -D / 2 - T / 2));
            Box("Jamb_L", door, new Vector3(-0.53f, 1.05f, 0), new Vector3(0.06f, 2.1f, 0.16f), mWhite);
            Box("Jamb_R", door, new Vector3( 0.53f, 1.05f, 0), new Vector3(0.06f, 2.1f, 0.16f), mWhite);
            Box("Head",   door, new Vector3(0, 2.13f, 0),       new Vector3(1.12f, 0.06f, 0.16f), mWhite);

            // Leaf on its hinge, opened 100 deg into the room
            var pivot = Group("DoorPivot", door, new Vector3(-0.49f, 0, 0.05f), new Vector3(0, -100, 0));
            var leaf = Box("Leaf", pivot, new Vector3(0.48f, 1.04f, 0), new Vector3(0.96f, 2.06f, 0.045f), mWood);
            Box("Window", leaf.transform, new Vector3(0, 0.25f, 0), new Vector3(0.25f, 0.2f, 1.05f), mGlass, default, false);
            Box("Handle_In",  pivot, new Vector3(0.86f, 1.0f,  0.05f), new Vector3(0.14f, 0.025f, 0.025f), mMetal, default, false);
            Box("Handle_Out", pivot, new Vector3(0.86f, 1.0f, -0.05f), new Vector3(0.14f, 0.025f, 0.025f), mMetal, default, false);
            Box("KickPlate",  pivot, new Vector3(0.48f, 0.12f, 0.025f), new Vector3(0.9f, 0.2f, 0.005f), mMetal, default, false);

            // Room number on the corridor side (readable from the corridor, -Z side)
            Box("CorridorSign", room, new Vector3(1.7f, 2.45f, -D / 2 - T - 0.006f), new Vector3(0.5f, 0.2f, 0.01f), mAccent, default, false);
            Text("CorridorSignText", room, "ROOM " + spec.number, new Vector3(1.7f, 2.45f, -D / 2 - T - 0.013f), Vector3.zero, 0.08f, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            // Name plate next to the door, corridor side
            Box("NamePlate", room, new Vector3(2.65f, 1.55f, -D / 2 - T - 0.006f), new Vector3(0.42f, 0.12f, 0.01f), mLabel, default, false);
            Text("NamePlateText", room, spec.patientName, new Vector3(2.65f, 1.55f, -D / 2 - T - 0.013f), Vector3.zero, 0.04f, new Color(0.1f, 0.2f, 0.3f));

            // Hand sanitizer inside, next to the door
            var gel = Group("GelDispenser", room, new Vector3(0.85f, 1.2f, -D / 2 + 0.05f));
            Box("Body", gel, Vector3.zero, new Vector3(0.11f, 0.22f, 0.09f), mWhite, default, false);
            Box("Nozzle", gel, new Vector3(0, -0.12f, 0.01f), new Vector3(0.03f, 0.03f, 0.03f), mAccent, default, false);
            return pivot;
        }

        // ------------------------------------------------------------------ Window

        /// <summary>
        /// Window in a wall. The local frame of the window group has its outside towards -X
        /// (west wall: no rotation; north wall: rotated 90 deg). "width" is the opening width.
        /// </summary>
        static void BuildWindow(Transform room, Vector3 pos, Vector3 euler, float width)
        {
            var win = Group("Window", room, pos, euler);
            const float y0 = 0.9f, y1 = 2.2f;
            float half = width / 2;
            Box("Frame_Bottom", win, new Vector3(0, y0, 0), new Vector3(0.14f, 0.05f, width), mWhite);
            Box("Frame_Top",    win, new Vector3(0, y1, 0), new Vector3(0.14f, 0.05f, width), mWhite);
            Box("Frame_A",      win, new Vector3(0, (y0 + y1) / 2, -half), new Vector3(0.14f, y1 - y0, 0.05f), mWhite);
            Box("Frame_B",      win, new Vector3(0, (y0 + y1) / 2,  half), new Vector3(0.14f, y1 - y0, 0.05f), mWhite);
            Box("Mullion",      win, new Vector3(0, (y0 + y1) / 2, 0), new Vector3(0.06f, y1 - y0, 0.04f), mWhite, default, false);
            var glass = Box("Glass", win, new Vector3(0, (y0 + y1) / 2, 0), new Vector3(0.01f, y1 - y0, width), mGlass, default, false);
            glass.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            Box("Sill", win, new Vector3(0.1f, y0 - 0.02f, 0), new Vector3(0.22f, 0.03f, width + 0.15f), mWhite);

            // Outside sky (unlit plane, casts no shadow)
            // (on the ceiling layer too, so it disappears in the top-down ward view)
            _ceilingObjects.Add(Prim(PrimitiveType.Quad, "SkyBackdrop", win, new Vector3(-1.2f, 1.6f, 0), new Vector3(8, 5, 1), mSky,
                                     new Vector3(0, -90, 0), false, false));

            // Raised venetian blind
            for (int i = 0; i < 6; i++)
                Box("BlindSlat_" + i, win, new Vector3(0.09f, y1 - 0.06f - i * 0.018f, 0), new Vector3(0.05f, 0.006f, width - 0.1f), mWhite, default, false);
        }

        // ------------------------------------------------------------------ Bed + patient

        static PatientInfo BuildBedAndPatient(Transform room, RoomSpec spec)
        {
            // Bed centered at (-0.5, 0, 1.4) in the room — head against the north wall, length along Z
            var bed = Group("MedicalBed", room, new Vector3(-0.5f, 0, 1.4f));
            Box("Frame",      bed, new Vector3(0, 0.40f, 0),  new Vector3(0.95f, 0.10f, 2.0f), mPlastic);
            Box("Base",       bed, new Vector3(0, 0.16f, 0),  new Vector3(0.70f, 0.06f, 1.7f), mDarkMetal);
            Box("LiftColumn", bed, new Vector3(0, 0.28f, 0),  new Vector3(0.25f, 0.20f, 0.6f), mDarkMetal);
            foreach (var (x, z) in new[] { (-0.38f, -0.88f), (0.38f, -0.88f), (-0.38f, 0.88f), (0.38f, 0.88f) })
            {
                Cyl("Leg",   bed, new Vector3(x, 0.15f, z), 0.025f, 0.2f, mMetal, default, false);
                Cyl("Wheel", bed, new Vector3(x, 0.05f, z), 0.05f, 0.04f, mRubber, new Vector3(0, 0, 90), false);
            }
            Box("Mattress", bed, new Vector3(0, 0.53f, 0), new Vector3(0.90f, 0.16f, 1.95f), mMattress);
            Box("Sheet",    bed, new Vector3(0, 0.615f, 0), new Vector3(0.92f, 0.012f, 1.96f), mSheet, default, false);
            Box("Headboard", bed, new Vector3(0, 0.80f, 1.0f),  new Vector3(1.00f, 0.80f, 0.05f), mAccent);
            Box("Footboard", bed, new Vector3(0, 0.66f, -1.0f), new Vector3(1.00f, 0.52f, 0.05f), mAccent);
            Box("Footboard_Top", bed, new Vector3(0, 0.93f, -1.0f), new Vector3(1.02f, 0.04f, 0.07f), mWhite, default, false);
            // Window-side rail raised / room-side rail lowered so the robot can reach the patient
            Box("SideRail_Up",   bed, new Vector3(-0.49f, 0.80f, 0.45f), new Vector3(0.03f, 0.05f, 0.9f), mMetal);
            Box("SideRail_Up2",  bed, new Vector3(-0.49f, 0.70f, 0.45f), new Vector3(0.03f, 0.03f, 0.9f), mMetal, default, false);
            Box("SideRail_Down", bed, new Vector3( 0.49f, 0.47f, 0.45f), new Vector3(0.03f, 0.05f, 0.9f), mMetal);
            Box("BedRemote", bed, new Vector3(-0.51f, 0.66f, 0.2f), new Vector3(0.025f, 0.14f, 0.06f), mWhite, default, false);
            Box("Pillow", bed, new Vector3(0, 0.68f, 0.78f), new Vector3(0.6f, 0.11f, 0.36f), mSheet, new Vector3(-12, 0, 0), false);

            // ---- Patient lying on their back (appearance varies per room)
            var skin = Mat("Skin_" + spec.number, spec.skin, 0.3f);
            var hair = Mat("Hair_" + spec.number, spec.hair, 0.2f);
            var gown = Mat("Gown_" + spec.number, spec.gown, 0.1f);

            var patient = Group("Patient", bed, Vector3.zero);
            var info = patient.gameObject.AddComponent<PatientInfo>();
            info.patientId = spec.patientId; info.fullName = spec.patientName;
            info.room = "Room " + spec.number; info.braceletId = spec.patientId;

            var head = Prim(PrimitiveType.Sphere, "Head", patient, new Vector3(0, 0.82f, 0.72f), new Vector3(0.2f, 0.19f, 0.23f), skin, default, false);
            Prim(PrimitiveType.Sphere, "Hair", patient, new Vector3(0, 0.81f, 0.77f), new Vector3(0.21f, 0.18f, 0.2f), hair, default, false);
            if (spec.longHair)
                Prim(PrimitiveType.Sphere, "LongHair", patient, new Vector3(0, 0.72f, 0.80f), new Vector3(0.34f, 0.06f, 0.3f), hair, default, false);
            Prim(PrimitiveType.Sphere, "Nose", head.transform, new Vector3(0, 0.5f, -0.05f), new Vector3(0.15f, 0.2f, 0.12f), skin, default, false);
            Prim(PrimitiveType.Sphere, "Eye_L", head.transform, new Vector3(-0.2f, 0.42f, 0.08f), Vector3.one * 0.08f, mBlack, default, false);
            Prim(PrimitiveType.Sphere, "Eye_R", head.transform, new Vector3( 0.2f, 0.42f, 0.08f), Vector3.one * 0.08f, mBlack, default, false);
            Cyl("Neck", patient, new Vector3(0, 0.76f, 0.59f), 0.05f, 0.08f, skin, new Vector3(90, 0, 0), false);
            Prim(PrimitiveType.Capsule, "Shoulders", patient, new Vector3(0, 0.71f, 0.48f), new Vector3(0.17f, 0.24f, 0.14f), gown, new Vector3(0, 0, 90), false);
            Prim(PrimitiveType.Capsule, "BodyUnderBlanket", patient, new Vector3(0, 0.66f, -0.15f), new Vector3(0.42f, 0.62f, 0.16f), mBlanket, new Vector3(90, 0, 0), false);
            Box("Blanket", patient, new Vector3(0, 0.64f, -0.25f), new Vector3(0.94f, 0.05f, 1.45f), mBlanket, default, false);
            Box("BlanketFold", patient, new Vector3(0, 0.675f, 0.38f), new Vector3(0.95f, 0.03f, 0.12f), mSheet, default, false);
            Prim(PrimitiveType.Sphere, "Feet", patient, new Vector3(0, 0.7f, -0.9f), new Vector3(0.36f, 0.12f, 0.14f), mBlanket, default, false);

            // Arms resting on the blanket; right arm (room side, +X) wears the wristband
            Transform Arm(string side, float x)
            {
                var a = Group("Arm_" + side, patient, new Vector3(x, 0.71f, 0));
                Prim(PrimitiveType.Capsule, "Sleeve", a, new Vector3(0, 0, 0.32f), new Vector3(0.09f, 0.14f, 0.09f), gown, new Vector3(90, 0, 0), false);
                Prim(PrimitiveType.Capsule, "Forearm", a, new Vector3(0, -0.005f, 0.0f), new Vector3(0.07f, 0.17f, 0.07f), skin, new Vector3(90, 0, 0), false);
                Prim(PrimitiveType.Sphere, "Hand", a, new Vector3(0, -0.01f, -0.2f), new Vector3(0.08f, 0.04f, 0.1f), skin, default, false);
                return a;
            }
            var armR = Arm("R", 0.27f);
            Arm("L", -0.27f);

            var bracelet = Cyl("Bracelet", armR, new Vector3(0, 0, -0.1f), 0.043f, 0.025f, mLabel, new Vector3(90, 0, 0), false);
            Text("BraceletText", armR, spec.patientId, new Vector3(0, 0.044f, -0.1f), new Vector3(90, 0, 0), 0.012f, Color.black, TextAnchor.MiddleCenter, FontStyle.Bold);
            info.handTarget = Group("HandTarget", armR, new Vector3(0, 0.08f, -0.22f));
            info.bracelet = bracelet.transform;

            // Bed card at the foot of the bed
            Box("BedCard", bed, new Vector3(0, 0.75f, -1.03f), new Vector3(0.3f, 0.16f, 0.01f), mLabel, default, false);
            Text("BedCardText", bed, $"{spec.patientName}\n{spec.patientId}  -  Rm {spec.number}", new Vector3(0, 0.75f, -1.037f), Vector3.zero, 0.03f, new Color(0.1f, 0.2f, 0.3f));

            // Vital signs simulator of this patient (drives the wall monitor of the room)
            var vit = patient.gameObject.AddComponent<VitalsSimulator>();
            vit.patient = info;
            vit.baseHeartRate = spec.hr; vit.baseSpO2 = spec.spo2; vit.baseSystolic = spec.sys;
            vit.baseDiastolic = spec.dia; vit.baseTemperature = spec.temp; vit.noiseSeed = spec.seed;
            return info;
        }

        // ------------------------------------------------------------------ IV pole

        static void BuildIVPole(Transform room)
        {
            var iv = Group("IVPole", room, new Vector3(-1.3f, 0, 1.9f));
            for (int i = 0; i < 5; i++)
            {
                var leg = Group("Leg_" + i, iv, new Vector3(0, 0.06f, 0), new Vector3(0, i * 72f, 0));
                Box("Spoke", leg, new Vector3(0, 0, 0.16f), new Vector3(0.025f, 0.02f, 0.32f), mMetal, default, false);
                Prim(PrimitiveType.Sphere, "Caster", leg, new Vector3(0, -0.025f, 0.31f), Vector3.one * 0.05f, mRubber, default, false);
            }
            Cyl("Pole", iv, new Vector3(0, 1.0f, 0), 0.014f, 1.95f, mMetal);
            Box("HookBar", iv, new Vector3(0, 1.97f, 0), new Vector3(0.3f, 0.015f, 0.015f), mMetal, default, false);
            Box("Bag", iv, new Vector3(0.12f, 1.83f, 0), new Vector3(0.12f, 0.2f, 0.035f), Mat("IVBag", new Color(0.92f, 0.95f, 0.85f, 0.55f), 0.9f), default, false);
            Cyl("DripChamber", iv, new Vector3(0.12f, 1.68f, 0), 0.012f, 0.06f, mGlass, default, false);
            Box("Pump", iv, new Vector3(0, 1.2f, 0.06f), new Vector3(0.16f, 0.2f, 0.1f), mWhite, default, false);
            Box("PumpScreen", iv, new Vector3(0, 1.24f, 0.11f), new Vector3(0.11f, 0.06f, 0.005f), mGreenLed, default, false);

            // Tubing: curve from the bag to the patient's left hand (room-local frame)
            var tube = new GameObject("Tube").AddComponent<LineRenderer>();
            tube.transform.SetParent(iv, false);
            tube.useWorldSpace = false;
            tube.widthMultiplier = 0.006f;
            tube.sharedMaterial = Mat("Tube", new Color(0.9f, 0.95f, 1f, 0.7f), 0.8f);
            tube.shadowCastingMode = ShadowCastingMode.Off;
            Vector3 handL = new Vector3(-0.5f - 0.27f, 0.70f, 1.4f - 0.2f) - iv.localPosition;
            var p0 = new Vector3(0.12f, 1.65f, 0);
            tube.positionCount = 12;
            for (int i = 0; i < 12; i++)
            {
                float t = i / 11f;
                var p = Vector3.Lerp(p0, handL, t);
                p.y -= Mathf.Sin(t * Mathf.PI) * 0.45f;   // the tubing sags
                tube.SetPosition(i, p);
            }
        }

        // ------------------------------------------------------------------ Vital signs monitor

        static void BuildVitalsMonitor(Transform room, RoomSpec spec)
        {
            // Mounted on the north wall above the nightstand; screen facing -Z (into the room)
            var mon = Group("VitalsMonitor", room, new Vector3(0.55f, 1.65f, D / 2));
            Box("WallArm", mon, new Vector3(0, -0.24f, -0.06f), new Vector3(0.06f, 0.06f, 0.12f), mDarkMetal, default, false);
            Box("Housing", mon, new Vector3(0, 0, -0.1f), new Vector3(0.58f, 0.42f, 0.08f), mPlastic);
            Box("Screen",  mon, new Vector3(0, 0.01f, -0.141f), new Vector3(0.52f, 0.34f, 0.002f), mScreen, default, false);
            var screen = Group("ScreenContent", mon, new Vector3(0, 0.01f, -0.145f));
            string shortName = spec.patientName.Split(' ')[0] + " " + spec.patientName.Split(' ')[1][0] + ".";
            Text("Title", screen, $"{shortName}  -  RM {spec.number}", new Vector3(-0.245f, 0.155f, 0), Vector3.zero, 0.022f, new Color(0.7f, 0.8f, 0.9f), TextAnchor.UpperLeft);
            Text("HR",   screen, "HR   --",       new Vector3(0.245f, 0.12f, 0),  Vector3.zero, 0.045f, new Color(0.2f, 1f, 0.3f),  TextAnchor.UpperRight, FontStyle.Bold);
            Text("SpO2", screen, "SpO2  --",      new Vector3(0.245f, 0.05f, 0),  Vector3.zero, 0.035f, new Color(0.3f, 0.85f, 1f), TextAnchor.UpperRight, FontStyle.Bold);
            Text("BP",   screen, "BP --/--",      new Vector3(0.245f, -0.02f, 0), Vector3.zero, 0.032f, new Color(1f, 0.55f, 0.55f), TextAnchor.UpperRight, FontStyle.Bold);
            Text("Temp", screen, "T  --",         new Vector3(0.245f, -0.09f, 0), Vector3.zero, 0.032f, new Color(1f, 0.9f, 0.4f), TextAnchor.UpperRight, FontStyle.Bold);

            // ECG trace (animated by VitalsSimulator)
            var ecg = new GameObject("ECGLine").AddComponent<LineRenderer>();
            ecg.transform.SetParent(screen, false);
            ecg.useWorldSpace = false;
            ecg.widthMultiplier = 0.004f;
            ecg.sharedMaterial = Unlit("ECGGreen", new Color(0.2f, 1f, 0.3f));
            ecg.shadowCastingMode = ShadowCastingMode.Off;
            ecg.positionCount = 2;
            ecg.SetPosition(0, new Vector3(-0.24f, 0.03f, 0));
            ecg.SetPosition(1, new Vector3(0.01f, 0.03f, 0));
            Prim(PrimitiveType.Sphere, "PowerLed", mon, new Vector3(0.25f, -0.18f, -0.142f), Vector3.one * 0.012f, mGreenLed, default, false);
        }

        // ------------------------------------------------------------------ Nightstand + tablet

        static void BuildNightstand(Transform room)
        {
            var ns = Group("Nightstand", room, new Vector3(0.38f, 0, 2.15f));
            Box("Body", ns, new Vector3(0, 0.36f, 0), new Vector3(0.48f, 0.68f, 0.42f), mWhite);
            Box("Top",  ns, new Vector3(0, 0.71f, 0), new Vector3(0.52f, 0.03f, 0.45f), mWood);
            Box("Drawer", ns, new Vector3(0, 0.55f, -0.212f), new Vector3(0.42f, 0.18f, 0.01f), mWood, default, false);
            Box("Knob",   ns, new Vector3(0, 0.55f, -0.225f), new Vector3(0.08f, 0.02f, 0.02f), mMetal, default, false);
            Cyl("WaterGlass", ns, new Vector3(-0.12f, 0.78f, -0.05f), 0.035f, 0.11f, mGlass, default, false);
            Cyl("Water",      ns, new Vector3(-0.12f, 0.765f, -0.05f), 0.032f, 0.07f, Mat("Water", new Color(0.6f, 0.8f, 1f, 0.35f), 0.95f), default, false);
            Box("CallButtonBase", ns, new Vector3(0.12f, 0.735f, -0.05f), new Vector3(0.09f, 0.02f, 0.06f), mWhite, default, false);
            Cyl("CallButton", ns, new Vector3(0.12f, 0.75f, -0.05f), 0.02f, 0.015f, Mat("CallRed", new Color(0.9f, 0.15f, 0.15f), 0.6f, 0f, new Color(0.6f, 0.05f, 0.05f)), default, false);
            Cyl("Pot", ns, new Vector3(0.05f, 0.78f, 0.1f), 0.05f, 0.1f, Mat("Terracotta", new Color(0.75f, 0.4f, 0.25f), 0.2f), default, false);
            Prim(PrimitiveType.Sphere, "Leaves", ns, new Vector3(0.05f, 0.88f, 0.1f), new Vector3(0.14f, 0.12f, 0.14f), Mat("Leaves", new Color(0.25f, 0.55f, 0.25f), 0.2f), default, false);
        }

        /// <summary>Physical touch tablet standing on the nightstand, facing the patient.</summary>
        static void BuildBedsideTablet(Transform room, RoomSpec spec)
        {
            var screen = Mat("TabletScreen", new Color(0.04f, 0.09f, 0.12f), 0.9f, 0f, new Color(0.02f, 0.12f, 0.15f));
            var tab = Group("BedsideTablet", room, new Vector3(0.2f, 0.725f, 2.0f), new Vector3(0, 98, 0));
            Box("Foot", tab, new Vector3(0, 0.01f, 0.02f), new Vector3(0.1f, 0.02f, 0.08f), mDarkMetal, default, false);
            Box("Stem", tab, new Vector3(0, 0.06f, 0.03f), new Vector3(0.02f, 0.1f, 0.02f), mDarkMetal, default, false);
            var body = Group("Body", tab, new Vector3(0, 0.16f, 0.02f), new Vector3(-15, 0, 0));
            Box("Shell", body, Vector3.zero, new Vector3(0.26f, 0.18f, 0.012f), mWhite, default, false);
            Box("Screen", body, new Vector3(0, 0, -0.0065f), new Vector3(0.24f, 0.16f, 0.001f), screen, default, false);
            Text("Name", body, spec.patientName, new Vector3(-0.11f, 0.06f, -0.008f), Vector3.zero, 0.018f, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
            Text("Room", body, "Room " + spec.number, new Vector3(-0.11f, 0.038f, -0.008f), Vector3.zero, 0.012f, new Color(0.6f, 0.75f, 0.8f), TextAnchor.MiddleLeft);
            var callBtn = Mat("TabletCall", new Color(0.12f, 0.64f, 0.66f), 0.5f, 0f, new Color(0.05f, 0.5f, 0.55f));
            var stopBtn = Mat("TabletStop", new Color(0.9f, 0.28f, 0.3f), 0.5f, 0f, new Color(0.6f, 0.1f, 0.1f));
            Box("CallButton", body, new Vector3(-0.035f, -0.045f, -0.0075f), new Vector3(0.14f, 0.045f, 0.001f), callBtn, default, false);
            Box("StopButton", body, new Vector3(0.075f, -0.045f, -0.0075f), new Vector3(0.06f, 0.045f, 0.001f), stopBtn, default, false);
            Text("CallText", body, "CALL ROBOT", new Vector3(-0.035f, -0.045f, -0.009f), Vector3.zero, 0.013f, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            Text("StopText", body, "STOP", new Vector3(0.075f, -0.045f, -0.009f), Vector3.zero, 0.013f, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        }

        // ------------------------------------------------------------------ Misc furniture

        static void BuildFurniture(Transform room, RoomSpec spec)
        {
            // Visitor armchair
            var chair = Group("VisitorChair", room, new Vector3(-2.45f, 0, -0.75f), new Vector3(0, 70, 0));
            var fabric = Mat("ChairFabric", new Color(0.25f, 0.45f, 0.55f), 0.15f);
            Box("Seat", chair, new Vector3(0, 0.45f, 0), new Vector3(0.55f, 0.1f, 0.5f), fabric);
            Box("Back", chair, new Vector3(0, 0.8f, -0.23f), new Vector3(0.55f, 0.6f, 0.08f), fabric, new Vector3(-8, 0, 0));
            Box("Arm_L", chair, new Vector3(-0.3f, 0.6f, 0), new Vector3(0.06f, 0.05f, 0.5f), mWood);
            Box("Arm_R", chair, new Vector3( 0.3f, 0.6f, 0), new Vector3(0.06f, 0.05f, 0.5f), mWood);
            foreach (var (x, z) in new[] { (-0.24f, -0.2f), (0.24f, -0.2f), (-0.24f, 0.2f), (0.24f, 0.2f) })
                Box("Leg", chair, new Vector3(x, 0.2f, z), new Vector3(0.04f, 0.4f, 0.04f), mWood, default, false);

            // Wardrobe against the east wall
            var wardrobe = Group("Wardrobe", room, new Vector3(W / 2 - 0.3f, 0, -0.2f));
            Box("Body", wardrobe, new Vector3(0, 1.0f, 0), new Vector3(0.58f, 2.0f, 1.0f), mWhite);
            Box("Door_L", wardrobe, new Vector3(-0.295f, 1.02f, -0.25f), new Vector3(0.01f, 1.9f, 0.48f), mWood, default, false);
            Box("Door_R", wardrobe, new Vector3(-0.295f, 1.02f, 0.25f), new Vector3(0.01f, 1.9f, 0.48f), mWood, default, false);
            Box("Knob_L", wardrobe, new Vector3(-0.305f, 1.05f, -0.04f), new Vector3(0.02f, 0.12f, 0.02f), mMetal, default, false);
            Box("Knob_R", wardrobe, new Vector3(-0.305f, 1.05f, 0.04f), new Vector3(0.02f, 0.12f, 0.02f), mMetal, default, false);

            // Pedal bin near the door
            var bin = Group("WasteBin", room, new Vector3(2.75f, 0, -2.2f));
            Cyl("Body", bin, new Vector3(0, 0.22f, 0), 0.14f, 0.44f, mMetal);
            Cyl("Lid", bin, new Vector3(0, 0.45f, 0), 0.145f, 0.02f, Mat("BinYellow", new Color(0.95f, 0.8f, 0.1f), 0.5f), default, false);

            // Medical gas outlets at the bed head (wall rail)
            var ramp = Group("MedicalGasRail", room, new Vector3(-0.5f, 1.35f, D / 2 - 0.04f));
            Box("Rail", ramp, Vector3.zero, new Vector3(1.6f, 0.18f, 0.06f), mWhite, default, false);
            Cyl("O2", ramp, new Vector3(-0.6f, 0, -0.04f), 0.025f, 0.04f, Mat("O2Green", new Color(0.1f, 0.7f, 0.3f), 0.6f), new Vector3(90, 0, 0), false);
            Cyl("Air", ramp, new Vector3(-0.5f, 0, -0.04f), 0.025f, 0.04f, mBlack, new Vector3(90, 0, 0), false);
            Cyl("Vac", ramp, new Vector3(0.6f, 0, -0.04f), 0.025f, 0.04f, mWhite, new Vector3(90, 0, 0), false);

            // Wall clock (south wall)
            var clock = Group("WallClock", room, new Vector3(-1.2f, 2.15f, -D / 2 + 0.02f));
            Cyl("Face", clock, Vector3.zero, 0.15f, 0.03f, mWhite, new Vector3(90, 0, 0), false);
            Box("HourHand", clock, new Vector3(0.03f, 0.02f, 0.02f), new Vector3(0.08f, 0.012f, 0.005f), mBlack, new Vector3(0, 0, 30), false);
            Box("MinHand",  clock, new Vector3(0, 0.05f, 0.022f), new Vector3(0.008f, 0.11f, 0.005f), mBlack, default, false);

            // Room sign inside, next to the door
            Box("RoomSign", room, new Vector3(0.85f, 1.65f, -D / 2 + 0.01f), new Vector3(0.36f, 0.14f, 0.01f), mAccent, default, false);
            Text("RoomSignText", room, "ROOM " + spec.number, new Vector3(0.85f, 1.65f, -D / 2 + 0.017f), new Vector3(0, 180, 0), 0.06f, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        }

        static void BuildRoomLights(Transform room, bool castShadows)
        {
            var lights = Group("Lighting", room, Vector3.zero);
            var warm = new Color(1f, 0.95f, 0.88f);
            int k = 0;
            foreach (var p in new[] { new Vector3(-0.6f, 0, 0.9f), new Vector3(1.4f, 0, -0.9f) })
            {
                var panel = Box("CeilingPanel_" + k, lights, new Vector3(p.x, H - 0.015f, p.z), new Vector3(1.0f, 0.03f, 0.6f), mPanelLight, default, false);
                panel.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
                _ceilingObjects.Add(panel);
                var l = new GameObject("PanelLight_" + k).AddComponent<Light>();
                l.transform.SetParent(lights, false);
                l.transform.localPosition = new Vector3(p.x, H - 0.25f, p.z);
                l.type = LightType.Point;
                l.range = 5.5f;
                l.intensity = 1.2f;
                l.color = warm;
                l.shadows = castShadows && k == 0 ? LightShadows.Soft : LightShadows.None;
                k++;
            }
            // Reading light above the bed (warm spot)
            var spot = new GameObject("ReadingLight").AddComponent<Light>();
            spot.transform.SetParent(lights, false);
            spot.transform.localPosition = new Vector3(-0.5f, 2.2f, 2.35f);
            spot.transform.localEulerAngles = new Vector3(70, 180, 0);
            spot.type = LightType.Spot;
            spot.spotAngle = 70;
            spot.range = 3f;
            spot.intensity = 1.2f;
            spot.color = new Color(1f, 0.88f, 0.72f);
            _ceilingObjects.Add(Box("ReadingLampHousing", lights, new Vector3(-0.5f, 2.25f, D / 2 - 0.06f), new Vector3(0.5f, 0.08f, 0.12f), mWhite, default, false));
        }

        // ================================================================== Corridor

        static void BuildCorridor(Transform ward)
        {
            var corr = Group("Corridor", ward, Vector3.zero);
            float x0 = WardWest - T, x1 = WardEast + T;               // outer extent
            float cx = (x0 + x1) / 2, len = x1 - x0;
            float cz = (CorrNorth + CorrSouth) / 2, depth = CorrNorth - CorrSouth;

            Box("Floor", corr, new Vector3(cx, -T / 2, cz - T / 2), new Vector3(len, T, depth + T), mFloor);
            _ceilingObjects.Add(Box("Ceiling", corr, new Vector3(cx, H + T / 2, cz - T / 2), new Vector3(len, T, depth + T), mCeiling));
            Box("Wall_South", corr, new Vector3(cx, H / 2, CorrSouth - T / 2), new Vector3(len, H, T), mWall);
            Box("Wall_West",  corr, new Vector3(WardWest - T / 2, H / 2, cz), new Vector3(T, H, depth), mWall);
            Box("Wall_East",  corr, new Vector3(WardEast + T / 2, H / 2, cz), new Vector3(T, H, depth), mWall);

            // Handrail along the south wall + skirting on both sides of the corridor
            var trim = Group("Trims", corr, Vector3.zero);
            Run(trim, "S", new Vector3(WardWest, 0, CorrSouth + 0.015f), new Vector3(WardEast, 0, CorrSouth + 0.015f), true);
            foreach (var spec in Rooms)
            {
                float o = spec.originX;
                Run(trim, "N_" + spec.number + "a", new Vector3(o - W / 2, 0, CorrNorth - 0.015f), new Vector3(o + 1.15f, 0, CorrNorth - 0.015f), true);
                Run(trim, "N_" + spec.number + "b", new Vector3(o + 2.25f, 0, CorrNorth - 0.015f), new Vector3(o + W / 2 + T, 0, CorrNorth - 0.015f), true);
            }

            // Ceiling lights
            var warm = new Color(1f, 0.96f, 0.9f);
            int k = 0;
            for (float x = -0.5f; x < WardEast; x += 4.5f, k++)
            {
                var panel = Box("CorridorPanel_" + k, corr, new Vector3(x, H - 0.015f, cz), new Vector3(1.2f, 0.03f, 0.4f), mPanelLight, default, false);
                panel.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
                _ceilingObjects.Add(panel);
                var l = new GameObject("CorridorLight_" + k).AddComponent<Light>();
                l.transform.SetParent(corr, false);
                l.transform.localPosition = new Vector3(x, H - 0.25f, cz);
                l.type = LightType.Point;
                l.range = 4.5f;
                l.intensity = 1.0f;
                l.color = warm;
                l.shadows = LightShadows.None;
            }

            // Ward name on the west end wall
            Text("WardName", corr, "CARDIOLOGY - WARD B", new Vector3(WardWest + 0.02f, 2.2f, cz), new Vector3(0, -90, 0), 0.09f, new Color(0.1f, 0.45f, 0.5f), TextAnchor.MiddleCenter, FontStyle.Bold);
        }

        // ================================================================== Pharmacy (corridor)

        static void BuildPharmacy(Transform ward)
        {
            // Against the corridor south wall, between room 12 and room 14, front facing +Z.
            // The cabinet is built in its own frame (open front towards local -X) and rotated by 90 deg.
            const float cabX = 4.6f, d = 0.45f;
            var cab = Group("MedicineCabinet", ward, new Vector3(cabX, 0, CorrSouth + d / 2), new Vector3(0, 90, 0));
            BuildCabinetGeometry(cab);

            // Robot waypoint in front of the cabinet (facing -Z, towards the cabinet)
            var wp = WaypointsRoot(ward);
            Group("WP_Cabinet", wp, new Vector3(cabX, 0, CorrSouth + d / 2 + 0.655f), new Vector3(0, 180, 0));
        }

        static void BuildCabinetGeometry(Transform cab)
        {
            const float h = 1.9f, w = 1.2f, d = 0.45f;
            Box("Back",   cab, new Vector3(d / 2 - 0.01f, h / 2, 0), new Vector3(0.02f, h, w), mWhite);
            Box("Side_S", cab, new Vector3(0, h / 2, -w / 2 + 0.015f), new Vector3(d, h, 0.03f), mWhite);
            Box("Side_N", cab, new Vector3(0, h / 2,  w / 2 - 0.015f), new Vector3(d, h, 0.03f), mWhite);
            Box("Top",    cab, new Vector3(0, h - 0.015f, 0), new Vector3(d, 0.03f, w), mWhite);
            Box("Plinth", cab, new Vector3(0, 0.05f, 0), new Vector3(d, 0.1f, w), mSkirting);
            float[] shelves = { 0.12f, 0.45f, 0.85f, 1.25f, 1.6f };
            foreach (var y in shelves)
            {
                Box("Shelf_" + y.ToString("0.00"), cab, new Vector3(0, y, 0), new Vector3(d - 0.02f, 0.02f, w - 0.06f), mWhite);
                Box("ShelfEdge", cab, new Vector3(-d / 2 + 0.01f, y + 0.015f, 0), new Vector3(0.015f, 0.03f, w - 0.06f), mAccent, default, false);
            }
            // Glass doors opened flat (170 deg) so the robot can reach the boxes
            var doorS = Group("GlassDoor_S_Pivot", cab, new Vector3(-d / 2, 0, -w / 2), new Vector3(0, -170, 0));
            Box("Glass", doorS, new Vector3(0, h / 2 + 0.05f, w / 4), new Vector3(0.01f, h - 0.2f, w / 2), mGlass, default, false);
            Box("Frame", doorS, new Vector3(0, h / 2 + 0.05f, w / 2 - 0.01f), new Vector3(0.02f, h - 0.2f, 0.02f), mAccent, default, false);
            var doorN = Group("GlassDoor_N_Pivot", cab, new Vector3(-d / 2, 0, w / 2), new Vector3(0, 170, 0));
            Box("Glass", doorN, new Vector3(0, h / 2 + 0.05f, -w / 4), new Vector3(0.01f, h - 0.2f, w / 2), mGlass, default, false);
            Box("Frame", doorN, new Vector3(0, h / 2 + 0.05f, -w / 2 + 0.01f), new Vector3(0.02f, h - 0.2f, 0.02f), mAccent, default, false);

            // Illuminated "WARD PHARMACY" sign with a green cross
            var sign = Group("Sign", cab, new Vector3(-d / 2 - 0.005f, h - 0.13f, 0));
            Box("Plate", sign, Vector3.zero, new Vector3(0.01f, 0.16f, 0.9f), mWhite, default, false);
            var green = Mat("CrossGreen", new Color(0.1f, 0.75f, 0.3f), 0.5f, 0f, new Color(0.1f, 1.4f, 0.35f));
            Box("Cross_V", sign, new Vector3(-0.008f, 0, -0.33f), new Vector3(0.005f, 0.12f, 0.04f), green, default, false);
            Box("Cross_H", sign, new Vector3(-0.008f, 0, -0.33f), new Vector3(0.005f, 0.04f, 0.12f), green, default, false);
            Text("SignText", sign, "WARD PHARMACY", new Vector3(-0.012f, 0, 0.06f), new Vector3(0, 90, 0), 0.06f, new Color(0.1f, 0.45f, 0.45f), TextAnchor.MiddleCenter, FontStyle.Bold);

            // Medicine boxes: 3 per shelf on the 0.85 m and 1.25 m shelves
            var boxes = Group("MedicineBoxes", cab, Vector3.zero);
            float[] zs = { -0.36f, 0f, 0.36f };
            for (int i = 0; i < Boxes.Length; i++)
            {
                float y = (i < 3 ? 0.85f : 1.25f) + 0.01f;
                CreateMedicineBox(boxes, new Vector3(-0.07f, y + 0.055f, zs[i % 3]), i);
            }

            // Generic supplies to fill the cabinet
            var supply = Mat("SupplyBox", new Color(0.92f, 0.92f, 0.88f), 0.2f);
            for (int i = 0; i < 4; i++)
                Box("Supplies_" + i, cab, new Vector3(0, 0.25f, -0.42f + i * 0.28f), new Vector3(0.3f, 0.22f, 0.22f), supply, default, false);
            for (int i = 0; i < 5; i++)
                Box("Gauze_" + i, cab, new Vector3(-0.02f, 0.53f, -0.44f + i * 0.22f), new Vector3(0.25f, 0.12f, 0.16f), supply, default, false);
            for (int i = 0; i < 6; i++)
                Cyl("Bottle_" + i, cab, new Vector3(0.02f, 1.69f, -0.45f + i * 0.18f), 0.04f, 0.16f, Mat("BottleAmber", new Color(0.6f, 0.35f, 0.1f, 0.8f), 0.9f), default, false);
        }

        static void CreateMedicineBox(Transform parent, Vector3 pos, int i)
        {
            var b = Boxes[i];
            // Box: depth 0.14 (X), height 0.10 (Y), width 0.20 (Z) — front face towards local -X
            var go = Box("Box_" + b.id, parent, pos, new Vector3(0.14f, 0.10f, 0.20f), Mat("Box_" + b.id, b.col, 0.4f));
            var rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true;          // resting on the shelf; the robot carries it as a child of the gripper
            rb.mass = b.g / 1000f;
            var mb = go.AddComponent<MedicineBox>();
            mb.boxId = b.id; mb.medicationName = b.med; mb.dose = b.dose;
            mb.patientId = b.pid; mb.patientName = b.pname; mb.weightGrams = b.g;

            // Label (child of an unscaled pivot to keep the text crisp)
            var face = Group("Label", parent, pos + new Vector3(-0.0705f, 0, 0), new Vector3(0, 90, 0));
            face.SetParent(go.transform, true);
            var lbl = Box("LabelPaper", face, Vector3.zero, new Vector3(0.18f, 0.07f, 0.002f), mLabel, default, false);
            lbl.transform.localPosition = new Vector3(0, -0.0065f, 0);
            Text("Text", face, $"{b.med}\n{b.pname}\n{b.dose}", new Vector3(0, -0.006f, -0.0015f), Vector3.zero, 0.017f, new Color(0.08f, 0.1f, 0.15f));
            Text("Id", face, b.id, new Vector3(0, 0.038f, -0.0015f), Vector3.zero, 0.014f, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        }

        // ================================================================== Robot charging dock (corridor)

        static void BuildRobotDock(Transform ward)
        {
            const float dockX = -1.2f;
            var dock = Group("RobotDock", ward, new Vector3(dockX, 0, CorrSouth));
            Box("Station", dock, new Vector3(0, 0.22f, 0.08f), new Vector3(0.5f, 0.44f, 0.16f), mWhite);
            Box("Contacts", dock, new Vector3(0, 0.12f, 0.165f), new Vector3(0.3f, 0.04f, 0.01f), mMetal, default, false);
            Box("Led", dock, new Vector3(0, 0.38f, 0.165f), new Vector3(0.2f, 0.03f, 0.005f), mGreenLed, default, false);
            Text("DockText", dock, "MEDIGUARD DOCK", new Vector3(0, 0.3f, 0.17f), new Vector3(0, 180, 0), 0.035f, new Color(0.1f, 0.4f, 0.45f), TextAnchor.MiddleCenter, FontStyle.Bold);
            var mark = Group("FloorMarking", dock, new Vector3(0, 0.002f, 0.65f));
            Box("M_N", mark, new Vector3(0, 0, 0.35f),  new Vector3(0.8f, 0.003f, 0.05f), mDockYellow, default, false);
            Box("M_S", mark, new Vector3(0, 0, -0.35f), new Vector3(0.8f, 0.003f, 0.05f), mDockYellow, default, false);
            Box("M_E", mark, new Vector3(0.375f, 0, 0), new Vector3(0.05f, 0.003f, 0.75f), mDockYellow, default, false);
            Box("M_W", mark, new Vector3(-0.375f, 0, 0), new Vector3(0.05f, 0.003f, 0.75f), mDockYellow, default, false);

            Group("WP_Dock", WaypointsRoot(ward), new Vector3(dockX, 0, CorrSouth + 0.65f), Vector3.zero);   // back to the station
        }

        static Transform WaypointsRoot(Transform ward)
        {
            var wp = ward.Find("Waypoints");
            return wp ? wp : Group("Waypoints", ward, Vector3.zero);
        }

        // ================================================================== Global lighting

        static void BuildLighting(Transform ward)
        {
            var lights = Group("GlobalLighting", ward, Vector3.zero);

            // Soft sunlight coming through the west window of room 12
            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.transform.SetParent(lights, false);
            sun.type = LightType.Directional;
            sun.transform.localEulerAngles = new Vector3(32, 80, 0);
            sun.color = new Color(1f, 0.93f, 0.82f);
            sun.intensity = 1.6f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;

            // Ambient: trilight (sky / equator / ground), no skybox (closed building)
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.62f, 0.66f, 0.70f);
            RenderSettings.ambientEquatorColor = new Color(0.50f, 0.50f, 0.48f);
            RenderSettings.ambientGroundColor = new Color(0.30f, 0.29f, 0.27f);
            RenderSettings.sun = sun;

            // Post-processing: ACES tonemapping, light bloom and vignette
            EnsureFolder(Root + "/Settings");
            string profPath = Root + "/Settings/HospitalVolumeProfile.asset";
            AssetDatabase.DeleteAsset(profPath);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, profPath);
            var tm = profile.Add<Tonemapping>(true); tm.mode.Override(TonemappingMode.ACES);
            var bloom = profile.Add<Bloom>(true); bloom.intensity.Override(0.35f); bloom.threshold.Override(1.0f); bloom.scatter.Override(0.6f);
            var vig = profile.Add<Vignette>(true); vig.intensity.Override(0.18f); vig.smoothness.Override(0.5f);
            var ca = profile.Add<ColorAdjustments>(true); ca.postExposure.Override(0.35f); ca.contrast.Override(8f); ca.saturation.Override(5f);
            foreach (var c in profile.components) AssetDatabase.AddObjectToAsset(c, profile);
            EditorUtility.SetDirty(profile);

            var vol = new GameObject("PostProcessVolume").AddComponent<Volume>();
            vol.transform.SetParent(lights, false);
            vol.isGlobal = true;
            vol.sharedProfile = profile;
        }

        // ================================================================== Camera

        static void BuildCamera()
        {
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            camGo.AddComponent<AudioListener>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.1f, 0.12f, 0.14f);
            cam.fieldOfView = 72;
            cam.nearClipPlane = 0.03f;
            camGo.transform.position = new Vector3(-2.8f, 2.6f, 0.6f);
            camGo.transform.LookAt(new Vector3(0.4f, 0.3f, 0.0f));
            var data = camGo.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        }

        // ================================================================== Helpers

        /// <summary>Returns the index of a user layer, creating it in the TagManager if needed.</summary>
        public static int EnsureLayer(string name)
        {
            int existing = LayerMask.NameToLayer(name);
            if (existing >= 0) return existing;
            var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = tagManager.FindProperty("layers");
            for (int i = 8; i < layers.arraySize; i++)
            {
                var p = layers.GetArrayElementAtIndex(i);
                if (!string.IsNullOrEmpty(p.stringValue)) continue;
                p.stringValue = name;
                tagManager.ApplyModifiedPropertiesWithoutUndo();
                return i;
            }
            Debug.LogWarning("[MediGuard] No free layer for " + name);
            return 0;
        }

        static void AddSceneToBuild(string path)
        {
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            list.RemoveAll(s => s.path == path);
            list.Insert(0, new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = list.ToArray();
        }
    }
}
