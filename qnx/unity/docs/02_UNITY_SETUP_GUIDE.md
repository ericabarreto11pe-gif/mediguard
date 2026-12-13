# MediGuard — Unity 6 robot simulator: setup guide (step 2)

Unity 6 is the robot simulator of MediGuard. **QNX is the only safety authority**; Unity moves the robot, measures raw
payload facts and freezes itself when something is wrong. Messages follow the shared spec
[`mediguard/protocol/PROTOCOL.md`](../../protocol/PROTOCOL.md) (v1).

```
QNX 8.0 safety controller  ── TCP 9090, one JSON object per line ──  Unity 6 (this folder)
 decisions, watchdogs,                                               robot, arm, gripper, MedicalBox,
 payload rules, SAFE_HOLD                                            payload sensor, dashboard, alerts
```

> Software demonstration only, not a certified medical device.
> These scripts were written without access to a Unity editor and were **not compiled here**. If the Console
> shows an error after import, send it to me with the file and line.

---

## 1. What is in `unity/Assets/Scripts`

| Folder | Script | Role | New / changed |
|---|---|---|---|
| Robot | `RobotMovement.cs` | Keyboard driving (Z/W/↑, S/↓, Q/←, D/→) | **Changed slightly** (see §2) |
| Robot | `RobotArm.cs` | Arm rotation E / A with min/max angles | **Changed slightly** |
| Robot | `RobotGripper.cs` | Space opens/closes, grabs the MedicalBox | **Changed slightly**, translated to English |
| Robot | `RobotController.cs` | Applies safety to the 3 scripts above, executes QNX commands, follows paths, telemetry | New |
| Robot | `PayloadSensor.cs` | Payload Guardian sensor: sends raw payload facts at 20 Hz | New |
| Environment | `MedicalBox.cs` | Payload physics: grip force, tilt, slip, drop, lost | New |
| Communication | `QnxMessage.cs` | All protocol names in one place + message wrapper | New |
| Communication | `MiniJson.cs` | Small JSON parser (JsonUtility cannot read `path:[[x,y],...]`) | New |
| Communication | `IQnxLink.cs` | Common interface: real QNX link or simulation | New |
| Communication | `QnxNetworkClient.cs` | TCP client, background threads, auto-reconnect, never blocks a frame | New |
| Communication | `SimulationMode.cs` | Emulated QNX controller for demos without QNX | New |
| Communication | `MessageDispatcher.cs` | Picks the link, parses messages on the main thread, raises events, sends heartbeats | New |
| Safety | `SafetyManager.cs` | Safety gate, highest priority. Decides what is allowed each frame | New |
| Safety | `WatchdogMonitor.cs` | Freezes the robot if QNX is silent > 250 ms | New |
| Safety | `EmergencyStop.cs` | Esc = emergency stop, H = operator hold, R = request resume | New |
| Safety | `FaultInjector.cs` | Fault Injection Lab, physical faults (F1–F9 or `fault_apply` from QNX) | New |
| UI | `DashboardBinder.cs` | Feeds your existing `MediGuardDashboardUI` with live data | New |
| UI | `AlertOverlay.cs` | Full-screen red SAFE_HOLD / EMERGENCY STOP alert with reason and Resume buttons | New |

Your **`MediGuardDashboardUI.cs` is used unchanged** (it is not in this folder: keep yours).

## 2. Changes made to your three scripts

All changes are marked `// [MediGuard]` in the code. Behaviour with the keyboard is the same, except for one bug fix.

- **RobotMovement**: `KeyCode.A` removed from "turn left". `A` is also the arm key in `RobotArm`, so pressing A used to
  turn the robot and move the arm at the same time. Added `speedFactor` (safety speed limit) and `IsManualInput`.
- **RobotArm**: added `CurrentAngle`, `IsManualInput`, `SetRemoteTarget(angle)` (used during LOAD / RELEASE), and the
  arm now starts from the angle set in the scene instead of snapping to 0.
- **RobotGripper**: comments and headers in English. Added `manipulationLocked` (Space ignored while safety forbids
  it, a held box is never dropped by a lock), `IsOpen`, `IsHolding`, `HeldObject`, `Open()`, `Close()`,
  `ForceGrab(obj)` (LOAD / REGRIP), `ForceDrop()` (fault), and `OnGrabbed` / `OnReleased` events.

## 3. Install

1. Copy `unity/Assets/Scripts/` into your project's `Assets/Scripts/`.
2. **Delete your old `RobotMovement.cs`, `RobotArm.cs`, `RobotGripper.cs`** if they live in another folder, otherwise
   Unity reports "type already defined". Components already attached keep working (same class names).
3. *Edit > Project Settings > Player > Active Input Handling* = **Input Manager (Old)** or **Both** (the scripts use
   `Input.GetKey`, like yours).
4. TextMeshPro: already in Unity 6. If asked, click *Import TMP Essentials*.

## 4. Scene `robot_medical`: where to put each script

GameObject names are kept exactly as you created them.

```
MediGuardSystems            (new empty GameObject)
   MessageDispatcher, SimulationMode, QnxNetworkClient,
   SafetyManager, WatchdogMonitor, EmergencyStop, FaultInjector
Robot                       RobotMovement (yours), RobotController, PayloadSensor
 ├ Chassis
 ├ Screen
 ├ Wheel_Left
 ├ Wheel_Right
 └ Arm_Base
    └ Arm                   RobotArm (yours)
       └ Gripper            RobotGripper (yours)
          ├ Gripper_Finger_Left
          ├ Gripper_Finger_Right
          └ GripPoint       (new empty child, where the box sits when held)
MedicalBox                  MedicalBox, tag "MedicalBox", BoxCollider2D, Rigidbody2D (optional)
Canvas                      MediGuardDashboardUI (yours), DashboardBinder, AlertOverlay
 └ SafeHoldOverlay          (new full-screen Panel, inactive by default, see §6)
Room204, Home               (optional empty markers for the simulation)
```

## 5. Inspector references

Most references are found automatically if left empty; assigning them explicitly is safer.

| Component (GameObject) | Field | Drag here |
|---|---|---|
| **MessageDispatcher** (MediGuardSystems) | Mode | `Simulation` (no QNX) or `Qnx` |
| | Simulation | MediGuardSystems (SimulationMode) |
| | Network | MediGuardSystems (QnxNetworkClient) |
| **QnxNetworkClient** | Host / Port | QNX IP address / `9090` (only used in `Qnx` mode) |
| **SimulationMode** | Room 204 Point | `Room204` marker (empty = (32, 16.5) from the spec) |
| | Home Point | `Home` marker (empty = robot start position = pharmacy) |
| | Robot | Robot |
| | Use Corridor | on only if your scene uses the spec layout (corridor y = 10) |
| **SafetyManager** | Dispatcher | MediGuardSystems |
| **WatchdogMonitor** | Dispatcher, Safety | MediGuardSystems; Link Timeout = 0.25 |
| **EmergencyStop** | Safety | MediGuardSystems |
| **FaultInjector** | Dispatcher, Safety | MediGuardSystems |
| | Robot, Payload Sensor | Robot |
| | Medical Box | MedicalBox |
| **RobotController** (Robot) | Movement | Robot |
| | Arm | Robot/Arm_Base/Arm |
| | Gripper | Robot/Arm_Base/Arm/Gripper |
| | Safety, Dispatcher, Watchdog | MediGuardSystems |
| | Medical Box | MedicalBox |
| | Obstacle Mask | *Nothing* by default (walls must not pause the robot). Create an **Obstacle** layer for carts / people and tick it here |
| **PayloadSensor** (Robot) | Dispatcher | MediGuardSystems |
| | Gripper / Box | Gripper / MedicalBox |
| **RobotGripper** (Gripper) | Left Finger / Right Finger | Gripper_Finger_Left / Gripper_Finger_Right |
| | Grip Point | GripPoint |
| **MedicalBox** | (no references) | Rigidbody2D, if any: **Gravity Scale = 0** (top view) |
| **DashboardBinder** (Canvas) | Dashboard | Canvas (MediGuardDashboardUI) |
| | Dispatcher, Safety, Watchdog | MediGuardSystems |
| | Robot | Robot |
| | Optional texts | TMP texts for link mode, payload, QNX state, obstacle, last verdict |
| **AlertOverlay** (Canvas) | Overlay Root | SafeHoldOverlay |
| | Overlay Background | SafeHoldOverlay (Image) |
| | Title / Reason / Verdict Text | 3 TMP texts inside the overlay |
| | Resume Button / Abort Return Button | 2 Buttons inside the overlay |
| | Warning Banner / Warning Text | optional orange banner + TMP |
| | Emergency Stop Button | optional always-visible red button |
| **MediGuardDashboardUI** | Robot Transform | Robot (already in your script) |

## 6. Building the red SAFE_HOLD overlay (2 minutes)

1. Canvas > right-click > *UI > Panel*, rename **SafeHoldOverlay**, stretch to full screen, colour red with alpha ~0.5.
2. Inside: *UI > Text - TextMeshPro* ×3 (Title, Reason, Verdict) and *UI > Button - TextMeshPro* ×2
   ("Resume (R)", "Abort and return").
3. Untick SafeHoldOverlay (inactive): `AlertOverlay` shows it automatically.
4. Put `AlertOverlay` on the **Canvas** (not on SafeHoldOverlay itself, or it would disable itself).

## 7. Scale and layout

PROTOCOL.md uses **metres, 1 Unity unit = 1 m, top view, y up**: pharmacy (4, 10), corridor y = 10, Room 204 at (32, 16.5).
In `Qnx` mode, QNX sends paths in those coordinates, so the hospital scene must follow that layout.
For a small test scene, use `SimulationMode` with `Room204`/`Home` markers and *Use Corridor* off.
Path speed is 1.2 m/s (`RobotController.pathSpeed`); your keyboard speed (`RobotMovement.speed = 3`) is unchanged.

## 8. Controls

| Key | Action |
|---|---|
| Z / W / ↑, S / ↓, Q / ←, D / → | Drive (only when safety allows it and no QNX path is running) |
| E / A | Arm |
| Space | Gripper open / close (forbidden in WARNING, SAFE_HOLD, EMERGENCY_STOP) |
| **Esc** | **Emergency stop** (local freeze + `emergency_stop` to QNX) |
| H | Operator hold |
| R | Request resume (`recovery_request`, QNX checks S1–S6) |
| M | *(simulation)* Start delivery mission to Room 204 |
| G | *(simulation)* Staff re-secures the package (REGRIP) |
| F1 / F2 / F3 | Package unstable (toggle) / drop / lost (toggle) |
| F4 / F5 | Payload sensor freeze (toggle) / obstacle (toggle) |
| F6 / F7 | Communication loss 2 s / Unity crash 3 s |
| F9 | Clear all physical faults |
| F10 / F11 | *(simulation)* Patient desaturation / patient monitor crash |

## 9. Safety behaviour (what the jury sees)

Priority: **EMERGENCY_STOP > SAFE_HOLD > WARNING > QNX commands > keyboard**.

When QNX says SAFE_HOLD, or Unity loses QNX for 250 ms, or Esc is pressed, in the same frame Unity:
1. disables driving, 2. freezes the arm, 3. locks the gripper (it keeps the box), 4. shows SAFE_HOLD,
5. shows the red overlay, 6. with the reason and the QNX rule, 7. **stays frozen until QNX sends RESUME**,
which QNX only does after an operator's `recovery_request` passed its checks. Unity never unfreezes itself.

## 10. Demo scenarios in simulation mode

1. **Normal delivery**: Play, wait ~2 s for ACTIVE, press **M**. LOAD (2 s), drive to Room 204, RELEASE (2 s), return.
2. **Payload Guardian, unstable**: during transit press **F1**. QNX classifies UNSTABLE → WARNING, speed 40 %.
   Keep it on: the box slips → SLIPPING → SAFE_HOLD before the fall. Press F1 again, **G** (re-secure), wait 3 s, **R**.
3. **Package dropped**: press **F2** in transit → DROPPED → SAFE_HOLD, red overlay. **R** is refused (S5: payload not
   secured). Press **G**, then **R** → RECOVERY 30 % for 3 s → ACTIVE, mission continues.
   Or click *Abort and return*: CLEAR_PAYLOAD and return to the pharmacy.
4. **Communication loss**: **F6** → Unity freezes within 250 ms, QNX applies C1. After 3 s of healthy link, **R**.
5. **Emergency stop**: **Esc** anytime. Resume with **R**.
6. **Obstacle**: **F5** → O1 WARNING, robot paused; F5 again → it continues by itself.

## 11. Switching to the real QNX controller

1. `MessageDispatcher.Mode = Qnx`, set `QnxNetworkClient.Host` / `Port`.
2. The QNX gateway must expose the TCP 9090 endpoint of PROTOCOL.md. **That QNX-side change is step 3 and is not done
   yet**; until then, use Simulation mode or the React thread's Node.js bridge/QNX simulator.
3. Nothing else changes in the scene: the same scripts, messages and safety rules are used.
