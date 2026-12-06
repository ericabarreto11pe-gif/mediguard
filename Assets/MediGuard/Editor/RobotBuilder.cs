using MediGuard.Robot;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using static MediGuard.EditorTools.MGBuild;

namespace MediGuard.EditorTools
{
    /// <summary>
    /// PHASE 2 — Adds the MediGuard robot to the hospital ward scene and bakes the NavMesh.
    ///
    /// Robot (local frame: forward = +Z, origin on the floor):
    ///   - "stadium" mobile base 0.5 x 0.58 m with 2 drive wheels + 2 casters, front lidar
    ///   - column + head with a screen face (eyes) + status beacon
    ///   - 4-axis arm (shoulder yaw, shoulder pitch, elbow, wrist), segments 0.38 m / 0.34 m
    ///   - 2-finger gripper with load cell and laser scanner (barcode / wristband)
    ///
    /// Menu: MediGuard > 2 - Add Robot + NavMesh
    /// </summary>
    public static class RobotBuilder
    {
        const float AgentRadius = 0.30f, AgentHeight = 1.3f;

        [MenuItem("MediGuard/2 - Add Robot + NavMesh", priority = 2)]
        public static void BuildMenu() => Build();

        [MenuItem("MediGuard/Rebuild All", priority = 20)]
        public static void BuildAll()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            HospitalRoomBuilder.Build();
            Build();
            UIBuilder.Build();
        }

        public static void Build()
        {
            var room = GameObject.Find(HospitalRoomBuilder.WardRootName);
            if (!room)
            {
                EditorSceneManager.OpenScene(HospitalRoomBuilder.ScenePath);
                room = GameObject.Find(HospitalRoomBuilder.WardRootName);
            }
            var old = GameObject.Find("MediGuardRobot");
            if (old) Object.DestroyImmediate(old);

            BakeNavMesh(room);
            var robot = BuildRobot(room.transform);

            // Test shortcuts (keyboard + on-screen buttons)
            var sys = GameObject.Find("_Systems");
            if (!sys) sys = new GameObject("_Systems");
            var demo = sys.GetComponent<DemoKeyboardControls>();
            if (!demo) demo = sys.AddComponent<DemoKeyboardControls>();
            demo.robot = robot;

            var scene = room.scene;
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("[MediGuard] Robot + NavMesh generated.");
        }

        // ================================================================== NavMesh

        static void BakeNavMesh(GameObject room)
        {
            // Resize the "Humanoid" agent type (id 0) to the robot dimensions
            var settingsAsset = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/NavMeshAreas.asset");
            if (settingsAsset.Length > 0)
            {
                var so = new SerializedObject(settingsAsset[0]);
                var s0 = so.FindProperty("m_Settings").GetArrayElementAtIndex(0);
                s0.FindPropertyRelative("agentRadius").floatValue = AgentRadius;
                s0.FindPropertyRelative("agentHeight").floatValue = AgentHeight;
                s0.FindPropertyRelative("agentClimb").floatValue = 0.04f;
                s0.FindPropertyRelative("agentSlope").floatValue = 10f;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            var surface = room.GetComponent<NavMeshSurface>();
            if (!surface) surface = room.AddComponent<NavMeshSurface>();
            surface.agentTypeID = 0;
            surface.collectObjects = CollectObjects.Children;
            surface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;   // only "solid" objects count
            surface.layerMask = ~0;
            surface.overrideVoxelSize = true;    // fine voxels: NavMesh close to the floor and accurate passages
            surface.voxelSize = 0.04f;
            surface.BuildNavMesh();

            string path = Root + "/Scenes/HospitalRoom_NavMesh.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(surface.navMeshData, path);
            EditorUtility.SetDirty(surface);
        }

        // ================================================================== Robot

        static MediGuardRobot BuildRobot(Transform room)
        {
            var white  = Mat("RobotWhite", new Color(0.94f, 0.95f, 0.97f), 0.65f);
            var teal   = Mat("RobotTeal",  new Color(0.10f, 0.58f, 0.62f), 0.55f);
            var joint  = Mat("RobotJoint", new Color(0.18f, 0.20f, 0.23f), 0.6f, 0.6f);
            var rubber = Mat("Rubber",     new Color(0.12f, 0.12f, 0.13f), 0.25f);
            var screen = Mat("RobotScreen",new Color(0.02f, 0.03f, 0.05f), 0.9f, 0f, new Color(0.0f, 0.02f, 0.04f));
            var eye    = Mat("RobotEye",   new Color(0.3f, 0.9f, 1f), 0.8f, 0f, new Color(0.4f, 2.2f, 3f));
            var lens   = Mat("ScannerLens",new Color(0.8f, 0.1f, 0.1f), 0.9f, 0f, new Color(1.5f, 0.1f, 0.1f));
            // Beacon material: emission enabled (color driven at runtime by BeaconLight)
            var beaconMat = Mat("BeaconLight", new Color(0.15f, 1f, 0.3f), 0.9f, 0f, new Color(0.3f, 3f, 0.6f));

            var wp = room.Find("Waypoints");
            var dock = wp.Find("WP_Dock");

            var root = new GameObject("MediGuardRobot");
            root.transform.SetPositionAndRotation(dock.position, dock.rotation);

            // ---------------------------------------------------------------- Mobile base
            var body = Group("Body", root.transform, Vector3.zero);
            Box("Chassis_Mid", body, new Vector3(0, 0.17f, 0), new Vector3(0.5f, 0.16f, 0.08f), white, default, false);
            Cyl("Chassis_Front", body, new Vector3(0, 0.17f, 0.04f), 0.25f, 0.16f, white, default, false);
            Cyl("Chassis_Back",  body, new Vector3(0, 0.17f, -0.04f), 0.25f, 0.16f, white, default, false);
            Cyl("Bumper_Front", body, new Vector3(0, 0.08f, 0.04f), 0.258f, 0.05f, rubber, default, false);
            Cyl("Bumper_Back",  body, new Vector3(0, 0.08f, -0.04f), 0.258f, 0.05f, rubber, default, false);
            var led1 = Cyl("LedStrip_Front", body, new Vector3(0, 0.255f, 0.04f), 0.252f, 0.018f, beaconMat, default, false);
            var led2 = Cyl("LedStrip_Back",  body, new Vector3(0, 0.255f, -0.04f), 0.252f, 0.018f, beaconMat, default, false);
            Cyl("Deck", body, new Vector3(0, 0.27f, 0), 0.24f, 0.02f, Mat("RobotDeck", new Color(0.75f, 0.78f, 0.8f), 0.4f), default, false);
            foreach (float x in new[] { -0.265f, 0.265f })
            {
                Cyl("Wheel", body, new Vector3(x, 0.085f, 0), 0.085f, 0.045f, rubber, new Vector3(0, 0, 90), false);
                Cyl("Hub", body, new Vector3(x * 1.06f, 0.085f, 0), 0.04f, 0.01f, teal, new Vector3(0, 0, 90), false);
            }
            Prim(PrimitiveType.Sphere, "Caster_F", body, new Vector3(0, 0.035f, 0.2f), Vector3.one * 0.07f, rubber, default, false);
            Prim(PrimitiveType.Sphere, "Caster_B", body, new Vector3(0, 0.035f, -0.2f), Vector3.one * 0.07f, rubber, default, false);
            Cyl("Lidar", body, new Vector3(0, 0.3f, 0.19f), 0.04f, 0.04f, joint, default, false);
            Cyl("LidarTop", body, new Vector3(0, 0.325f, 0.19f), 0.042f, 0.01f, teal, default, false);
            Box("DepthCamera", body, new Vector3(0, 0.2f, 0.29f), new Vector3(0.12f, 0.03f, 0.02f), joint, default, false);

            // ---------------------------------------------------------------- Column + head
            Box("Column", body, new Vector3(0, 0.585f, -0.1f), new Vector3(0.28f, 0.63f, 0.22f), white, default, false);
            Box("ColumnStripe", body, new Vector3(0, 0.6f, 0.012f), new Vector3(0.06f, 0.5f, 0.005f), teal, default, false);
            Box("ShoulderHousing", body, new Vector3(0, 0.92f, -0.04f), new Vector3(0.32f, 0.06f, 0.3f), white, default, false);
            Text("NameTag", body, "MEDIGUARD", new Vector3(0, 0.6f, 0.016f), new Vector3(0, 180, 90), 0.032f, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            Text("NameTagBack", body, "MEDIGUARD", new Vector3(0, 0.6f, -0.212f), new Vector3(0, 0, 0), 0.04f, new Color(0.1f, 0.45f, 0.5f), TextAnchor.MiddleCenter, FontStyle.Bold);

            var head = Group("Head", body, new Vector3(0, 1.07f, -0.13f));
            Box("HeadShell", head, Vector3.zero, new Vector3(0.3f, 0.2f, 0.16f), white, default, false);
            Box("Face", head, new Vector3(0, 0, 0.081f), new Vector3(0.26f, 0.16f, 0.004f), screen, default, false);
            Box("Eye_L", head, new Vector3(-0.06f, 0.015f, 0.084f), new Vector3(0.04f, 0.05f, 0.003f), eye, default, false);
            Box("Eye_R", head, new Vector3( 0.06f, 0.015f, 0.084f), new Vector3(0.04f, 0.05f, 0.003f), eye, default, false);
            Box("Mouth", head, new Vector3(0, -0.045f, 0.084f), new Vector3(0.08f, 0.008f, 0.003f), eye, default, false);
            Cyl("Neck", body, new Vector3(0, 0.95f, -0.13f), 0.05f, 0.02f, joint, default, false);

            // ---------------------------------------------------------------- Beacon
            var beaconGo = Group("Beacon", head, new Vector3(0, 0.1f, 0));
            Cyl("BeaconBase", beaconGo, new Vector3(0, 0.015f, 0), 0.045f, 0.03f, joint, default, false);
            var dome = Prim(PrimitiveType.Sphere, "BeaconDome", beaconGo, new Vector3(0, 0.045f, 0), new Vector3(0.085f, 0.1f, 0.085f), beaconMat, default, false);
            dome.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            var glow = new GameObject("BeaconGlow").AddComponent<Light>();
            glow.transform.SetParent(beaconGo, false);
            glow.transform.localPosition = new Vector3(0, 0.12f, 0);
            glow.type = LightType.Point; glow.range = 1.6f; glow.intensity = 0.6f; glow.shadows = LightShadows.None;
            var rot = Group("Rotator", beaconGo, new Vector3(0, 0.045f, 0));
            var spot = new GameObject("RotatingSpot").AddComponent<Light>();
            spot.transform.SetParent(rot, false);
            spot.transform.localEulerAngles = new Vector3(8, 0, 0);
            spot.type = LightType.Spot; spot.spotAngle = 35; spot.range = 3f; spot.intensity = 1.2f; spot.shadows = LightShadows.None;

            var beacon = beaconGo.gameObject.AddComponent<BeaconLight>();
            beacon.dome = dome.GetComponent<Renderer>();
            beacon.extraRenderers = new[] { led1.GetComponent<Renderer>(), led2.GetComponent<Renderer>() };
            beacon.glow = glow;
            beacon.rotator = rot;
            beacon.rotatorLight = spot;

            // ---------------------------------------------------------------- Articulated arm
            var arm = root.AddComponent<RobotArm>();
            Cyl("ArmBase", body, new Vector3(0, 0.96f, 0.07f), 0.075f, 0.03f, joint, default, false);

            var yaw = Group("ShoulderYaw", root.transform, new Vector3(0, 0.975f, 0.07f));
            Cyl("Turret", yaw, new Vector3(0, 0.02f, 0), 0.06f, 0.04f, teal, default, false);

            var pitch = Group("ShoulderPitch", yaw, new Vector3(0, 0.06f, 0));
            Cyl("ShoulderJoint", pitch, Vector3.zero, 0.048f, 0.11f, joint, new Vector3(0, 0, 90), false);
            Box("UpperArm", pitch, new Vector3(0, 0, 0.19f), new Vector3(0.065f, 0.065f, 0.34f), white, default, false);
            Box("UpperArmStripe", pitch, new Vector3(0, 0.034f, 0.19f), new Vector3(0.02f, 0.004f, 0.25f), teal, default, false);

            var elbow = Group("Elbow", pitch, new Vector3(0, 0, 0.38f));
            Cyl("ElbowJoint", elbow, Vector3.zero, 0.042f, 0.095f, joint, new Vector3(0, 0, 90), false);
            Box("Forearm", elbow, new Vector3(0, 0, 0.17f), new Vector3(0.055f, 0.055f, 0.3f), white, default, false);
            Box("ForearmBand", elbow, new Vector3(0, 0, 0.29f), new Vector3(0.06f, 0.06f, 0.03f), teal, default, false);

            var wrist = Group("Wrist", elbow, new Vector3(0, 0, 0.34f));
            Cyl("WristJoint", wrist, Vector3.zero, 0.034f, 0.075f, joint, new Vector3(0, 0, 90), false);
            Cyl("LoadCell", wrist, new Vector3(0, 0, -0.005f), 0.036f, 0.015f, teal, new Vector3(90, 0, 0), false);
            // Palm (light) + linear rail on which the two fingers slide
            Box("Palm", wrist, new Vector3(0, 0, 0.02f), new Vector3(0.30f, 0.05f, 0.04f), white, default, false);
            Box("PalmStripe", wrist, new Vector3(0, 0.026f, 0.02f), new Vector3(0.22f, 0.004f, 0.02f), teal, default, false);
            Box("Rail", wrist, new Vector3(0, -0.03f, 0.03f), new Vector3(0.31f, 0.012f, 0.012f), joint, default, false);
            // Fingers: unscaled pivots (moved by RobotArm along local X) holding a tall teal blade
            // and a rubber pad on the inner face. Blade half-thickness 9 mm + pad 6 mm = 15 mm.
            var fingerMat = Mat("GripperFinger", new Color(0.10f, 0.62f, 0.66f), 0.5f);
            Transform Finger(string n, float side)
            {
                var f = Group(n, wrist, new Vector3(side * 0.14f, 0, 0));
                Box("Slider", f, new Vector3(0, -0.012f, 0.03f), new Vector3(0.03f, 0.05f, 0.035f), joint, default, false);
                Box("Blade", f, new Vector3(0, 0, 0.095f), new Vector3(0.018f, 0.075f, 0.11f), fingerMat, default, false);
                Box("Pad", f, new Vector3(-side * 0.012f, 0, 0.1f), new Vector3(0.006f, 0.06f, 0.08f), rubber, default, false);
                return f;
            }
            var fL = Finger("Finger_L", -1f);
            var fR = Finger("Finger_R", 1f);
            var grip = Group("GripPoint", wrist, new Vector3(0, 0, 0.09f));

            // Laser scanner on top of the gripper
            Box("Scanner", wrist, new Vector3(0.05f, 0.035f, 0.02f), new Vector3(0.035f, 0.025f, 0.035f), joint, default, false);
            Box("ScannerLens", wrist, new Vector3(0.05f, 0.035f, 0.038f), new Vector3(0.02f, 0.012f, 0.003f), lens, default, false);
            var scanOrigin = Group("ScannerOrigin", wrist, new Vector3(0.05f, 0.035f, 0.04f));
            var beam = new GameObject("ScanBeam").AddComponent<LineRenderer>();
            beam.transform.SetParent(root.transform, false);
            beam.useWorldSpace = true;
            beam.positionCount = 2;
            beam.widthMultiplier = 0.004f;
            beam.sharedMaterial = Unlit("ScanBeam", new Color(1f, 0.15f, 0.1f));
            beam.shadowCastingMode = ShadowCastingMode.Off;
            beam.enabled = false;

            arm.shoulderYaw = yaw; arm.shoulderPitch = pitch; arm.elbow = elbow; arm.wrist = wrist;
            arm.gripPoint = grip; arm.fingerL = fL; arm.fingerR = fR;
            arm.scannerOrigin = scanOrigin; arm.scanBeam = beam;

            // Initial rest pose (elbow folded)
            pitch.localEulerAngles = new Vector3(-75, 0, 0);
            elbow.localEulerAngles = new Vector3(140, 0, 0);
            wrist.localEulerAngles = new Vector3(-45, 0, 0);

            // ---------------------------------------------------------------- Navigation
            var agent = root.AddComponent<NavMeshAgent>();
            agent.agentTypeID = 0;
            agent.radius = AgentRadius;
            agent.height = AgentHeight;
            agent.baseOffset = -0.02f;   // compensates the NavMesh height (2 cm above the floor)
            agent.speed = 0.7f;
            agent.angularSpeed = 160f;
            agent.acceleration = 1.2f;
            agent.stoppingDistance = 0.02f;
            agent.autoBraking = true;
            agent.obstacleAvoidanceType = ObstacleAvoidanceType.HighQualityObstacleAvoidance;

            // ---------------------------------------------------------------- Controller
            var ctrl = root.AddComponent<MediGuardRobot>();
            ctrl.arm = arm;
            ctrl.beacon = beacon;
            ctrl.wpDock = dock;
            ctrl.wpCabinet = wp.Find("WP_Cabinet");
            root.AddComponent<ObstacleSensor>();     // front lidar (distance published to QNX)
            root.AddComponent<PayloadSensor>();      // gripper payload sensors (payload_telemetry)
            return ctrl;
        }
    }
}
