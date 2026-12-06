using System.Collections.Generic;
using MediGuard.Core;
using MediGuard.Data;
using MediGuard.Network;
using MediGuard.Robot;
using MediGuard.Room;
using UnityEngine;
using UnityEngine.UI;

namespace MediGuard.UI
{
    /// <summary>
    /// PANEL 2 — Nurse station (remote control).
    /// Patient list, medication selection and mission launch, emergency stop / resume / abort,
    /// manual driving pad, vital signs alert banner and mission history.
    /// </summary>
    public class NurseStationPanel : HudPanel
    {
        [Tooltip("Manual driving speed (m/s) and turn rate (deg/s).")]
        public float manualSpeed = 0.35f, manualTurn = 60f;

        private readonly List<(PatientRecord rec, Image bg, Text status)> _patientRows = new();
        private readonly List<(Prescription p, Image bg, Text label)> _medRows = new();
        private RectTransform _medList;
        private Text _medTitle;
        private Button _launchBtn;
        private Image _alert;
        private Text _alertText;
        private Text _manualHint;
        private HoldButton _fwd, _back, _left, _right;
        private readonly List<Text> _historyRows = new();

        private PatientRecord _selectedPatient;
        private Prescription _selectedMed;

        protected override void OnBuild(RectTransform root)
        {
            var bg = UIFactory.Panel("NurseStationPanel", root, Pal.Bg);
            UIFactory.Stretch(bg.rectTransform);
            UIFactory.VLayout(bg, 10, 14, 14, 12, 14);

            Header(bg.transform, "NURSE STATION", "Remote control of the MediGuard robot", Pal.Accent);

            // ---- Vital signs alert banner (hidden while everything is normal)
            _alert = UIFactory.Panel("AlertBanner", bg.transform, Pal.Red);
            UIFactory.Size(_alert, 54);
            _alertText = UIFactory.Label(_alert.transform, "", 15, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            UIFactory.Stretch(_alertText.rectTransform, 10, 4, 10, 4);
            _alert.gameObject.SetActive(false);

            // ---- Patients
            var patients = UIFactory.Card(bg.transform, "PATIENTS", out _);
            foreach (var rec in HospitalData.Patients)
            {
                var r = rec;
                var row = UIFactory.Panel("Patient_" + rec.id, patients, Pal.CardHi);
                UIFactory.Size(row, 36);
                var btn = row.gameObject.AddComponent<Button>();
                btn.onClick.AddListener(() => SelectPatient(r));
                UIFactory.HLayout(row, 8, 0, false).padding = new RectOffset(10, 10, 0, 0);
                var n = UIFactory.Label(row.transform, $"<b>{rec.name}</b>   <color=#{UIFactory.Hex(Pal.Muted)}>{rec.room}</color>", 14, Pal.Text);
                UIFactory.Size(n, -1, -1, 1);
                var st = UIFactory.Label(row.transform, "", 12, Pal.Muted, TextAnchor.MiddleRight);
                UIFactory.Size(st, -1, 110, 0);
                _patientRows.Add((rec, row, st));
            }

            // ---- Medication + mission launch
            _medList = UIFactory.Card(bg.transform, "MEDICATION", out _medTitle);
            _launchBtn = UIFactory.Button(bg.transform, "LAUNCH MISSION", Pal.Accent, Color.white, 16, LaunchMission);
            UIFactory.Size(_launchBtn, 44);

            // ---- Robot control
            var ctrl = UIFactory.Card(bg.transform, "ROBOT CONTROL", out _);
            var estop = UIFactory.Button(ctrl, "EMERGENCY STOP", Pal.Red, Color.white, 20,
                                         () => QnxLink.EmergencyStop("NURSE", "Emergency stop from the nurse station"));
            UIFactory.Size(estop, 52);
            var row2 = UIFactory.Rect("ResumeAbort", ctrl);
            UIFactory.Size(row2, 36);
            UIFactory.HLayout(row2, 8);
            UIFactory.Button(row2, "RESUME", Pal.Green, Pal.Dark, 14, () => QnxLink.RequestResume("NURSE"));
            UIFactory.Button(row2, "ABORT", Pal.Orange, Pal.Dark, 14, () => QnxLink.RequestAbort("NURSE"));
            UIFactory.Button(row2, "RESECURE", Pal.Blue, Pal.Dark, 13, () => QnxLink.RequestResecure("NURSE"));

            // ---- Manual driving pad
            var manual = UIFactory.Card(bg.transform, "MANUAL DRIVING", out _);
            var pad = UIFactory.Rect("Pad", manual);
            UIFactory.Size(pad, 76);
            UIFactory.HLayout(pad, 6);
            _left = PadButton(pad, "LEFT");
            var mid = UIFactory.Rect("Mid", pad);
            UIFactory.VLayout(mid, 4, 0, 0, 0, 0, true);
            _fwd = PadButton(mid, "FORWARD");
            _back = PadButton(mid, "BACK");
            _right = PadButton(pad, "RIGHT");
            _manualHint = UIFactory.Label(manual, "Available when the robot is idle or safety-stopped.", 11, Pal.Muted);
            UIFactory.Size(_manualHint, 16);

            // ---- Mission history
            var hist = UIFactory.Card(bg.transform, "MISSION HISTORY", out _, 3);
            UIFactory.Size(hist, -1, -1, -1, 1);
            for (int i = 0; i < 6; i++)
            {
                var t = UIFactory.Label(hist, "", 12, Pal.Text, TextAnchor.MiddleLeft, FontStyle.Normal, "History_" + i);
                UIFactory.Size(t, 17);
                _historyRows.Add(t);
            }

            SelectPatient(HospitalData.Patients[0]);
        }

        private static HoldButton PadButton(Transform parent, string text)
        {
            var b = UIFactory.Button(parent, text, Pal.CardHi, Pal.Text, 12, null, "Pad_" + text);
            return b.gameObject.AddComponent<HoldButton>();
        }

        // ------------------------------------------------------------------ Selection

        private void SelectPatient(PatientRecord rec)
        {
            _selectedPatient = rec;
            HudSelection.PatientId = rec.id;
            _selectedMed = rec.NextPrescription ?? (rec.prescriptions.Count > 0 ? rec.prescriptions[0] : null);

            foreach (var row in _medRows) Destroy(row.bg.gameObject);
            _medRows.Clear();
            _medTitle.text = $"MEDICATION  -  {rec.name}";
            foreach (var p in rec.prescriptions)
            {
                var pr = p;
                var row = UIFactory.Panel("Med_" + p.boxId, _medList, Pal.CardHi);
                UIFactory.Size(row, 34);
                row.gameObject.AddComponent<Button>().onClick.AddListener(() => _selectedMed = pr);
                var l = UIFactory.Label(row.transform, "", 13, Pal.Text);
                UIFactory.Stretch(l.rectTransform, 10, 0, 10, 0);
                _medRows.Add((p, row, l));
            }
            Refresh();
        }

        private void LaunchMission()
        {
            if (!Robot || _selectedPatient == null || _selectedMed == null) return;
            QnxLink.RequestMission(new MissionRequest
            {
                patientId = _selectedPatient.id, boxId = _selectedMed.boxId,
                medication = _selectedMed.medication, dose = _selectedMed.dose, requestedBy = "NURSE"
            });
        }

        // ------------------------------------------------------------------ Update

        protected override void Update()
        {
            base.Update();
            if (!Built || !Robot) return;
            // Manual driving is evaluated every frame for smooth motion
            float fwd = (_fwd.IsHeld ? 1f : 0f) - (_back.IsHeld ? 1f : 0f);
            float turn = (_right.IsHeld ? 1f : 0f) - (_left.IsHeld ? 1f : 0f);
            if (fwd != 0f || turn != 0f) Robot.ManualDrive(fwd * manualSpeed, turn * manualTurn);
        }

        protected override void Refresh()
        {
            var alarm = VitalsSimulator.FirstAlarm();
            bool blink = Mathf.PingPong(Time.unscaledTime * 2.5f, 1f) > 0.5f;

            // Alert banner: vital signs alarm has priority over safety stops
            string alert = null;
            if (alarm) alert = $"VITAL SIGNS ALERT  -  {alarm.RoomLabel}\n{alarm.patient.fullName}: {alarm.AlarmText}";
            else if (Robot && Robot.State == RobotState.SAFE_STOP) alert = $"ROBOT SAFE STOP ({Robot.SafeStopSource})\n{Robot.SafeStopReason}";
            _alert.gameObject.SetActive(alert != null);
            if (alert != null)
            {
                _alertText.text = alert;
                _alert.color = blink ? Pal.Red : new Color(0.55f, 0.12f, 0.14f);
            }

            // Patients
            foreach (var (rec, bg, status) in _patientRows)
            {
                bool sel = rec == _selectedPatient;
                bg.color = sel ? new Color(0.12f, 0.35f, 0.38f) : Pal.CardHi;
                var vitals = VitalsSimulator.For(rec.id);
                if (vitals)
                    status.text = vitals.IsAbnormal ? $"<color=#{UIFactory.Hex(Pal.Red)}><b>ALERT</b></color>"
                                                    : $"<color=#{UIFactory.Hex(Pal.Green)}>HR {vitals.HeartRate:0}  SpO2 {vitals.SpO2:0}</color>";
                else status.text = "no monitor";
            }

            // Medications
            foreach (var (p, bg, label) in _medRows)
            {
                bool sel = p == _selectedMed;
                bool done = _selectedPatient.delivered.Contains(p.boxId);
                bg.color = sel ? new Color(0.12f, 0.35f, 0.38f) : Pal.CardHi;
                label.text = $"<b>{p.medication}</b>   <color=#{UIFactory.Hex(Pal.Muted)}>{p.dose}  {p.boxId}</color>" +
                             (done ? $"   <color=#{UIFactory.Hex(Pal.Green)}>given</color>" : "");
            }

            if (Robot)
            {
                bool idle = Robot.State == RobotState.IDLE;
                _launchBtn.interactable = idle && _selectedMed != null;
                UIFactory.ButtonLabel(_launchBtn).text = idle ? "LAUNCH MISSION" : $"ROBOT BUSY ({Robot.State})";
                bool manualOk = idle || Robot.State == RobotState.SAFE_STOP;
                _manualHint.color = manualOk ? Pal.Green : Pal.Muted;
                _manualHint.text = manualOk ? "Manual driving enabled (hold a button)." : "Available when the robot is idle or safety-stopped.";

                // History (most recent first)
                for (int i = 0; i < _historyRows.Count; i++)
                {
                    if (i >= Robot.History.Count) { _historyRows[i].text = ""; continue; }
                    var h = Robot.History[i];
                    Color c = h.result switch
                    {
                        MissionResult.Success => Pal.Green,
                        MissionResult.Failed => Pal.Red,
                        MissionResult.Aborted => Pal.Orange,
                        _ => Pal.Blue
                    };
                    _historyRows[i].text = $"{h.startTime:HH:mm}  <b>{h.request.missionId}</b>  {h.request.medication} -> {h.request.patientId}  " +
                                           $"<color=#{UIFactory.Hex(c)}>{h.result}</color>  {h.Duration.TotalSeconds:0}s";
                }
            }
        }
    }
}
