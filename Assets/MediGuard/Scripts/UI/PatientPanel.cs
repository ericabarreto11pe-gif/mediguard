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
    /// PANEL 1 — Bedside touch tablet used by the patient.
    /// Shows identity, animated vital signs, the next medication due, and lets the patient
    /// call the robot or stop it. Mirrors the tablet of the patient in alarm, else of the mission
    /// patient, else of the patient selected at the nurse station.
    /// </summary>
    public class PatientPanel : HudPanel
    {

        private Text _hr, _spo2, _bp, _temp;
        private Image _hrTile, _spo2Tile, _bpTile, _tempTile;
        private Text _nextMed, _nextDose, _robotStatus;
        private Image _statusChip;
        private Button _callBtn;

        private Text _title, _name, _sub;

        /// <summary>Patient of the running mission (or in alarm), otherwise the one selected at the nurse station.</summary>
        private static string PatientId
        {
            get
            {
                var alarm = VitalsSimulator.FirstAlarm();
                if (alarm) return alarm.PatientId;
                var m = Robot ? Robot.CurrentMission : null;
                return m != null ? m.patientId : HudSelection.PatientId;
            }
        }
        private static PatientRecord Record => HospitalData.Find(PatientId);
        private static VitalsSimulator Vitals => VitalsSimulator.For(PatientId);

        protected override void OnBuild(RectTransform root)
        {
            var bg = UIFactory.Panel("PatientPanel", root, Pal.Bg);
            UIFactory.Stretch(bg.rectTransform);
            UIFactory.VLayout(bg, 8, 14, 14, 12, 14);

            // Header with status chip
            var head = UIFactory.Rect("HeaderRow", bg.transform);
            UIFactory.Size(head, 26);
            UIFactory.HLayout(head, 8, 0, false);
            _title = UIFactory.Label(head, "BEDSIDE TABLET", 13, Pal.Accent, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIFactory.Size(_title, -1, -1, 1);
            _statusChip = Chip(head, "STABLE", Pal.Green, 11);
            UIFactory.Size(_statusChip, 22, 110, 0);

            _name = UIFactory.Label(bg.transform, "-", 22, Pal.Text, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIFactory.Size(_name, 26);
            _sub = UIFactory.Label(bg.transform, "-", 13, Pal.Muted);
            UIFactory.Size(_sub, 16);

            // Vital signs: 2 rows of 2 tiles
            var row1 = UIFactory.Rect("VitalsRow1", bg.transform);
            UIFactory.Size(row1, 56);
            UIFactory.HLayout(row1, 8);
            _hrTile = VitalTile(row1, "HEART RATE  bpm", out _hr);
            _spo2Tile = VitalTile(row1, "SpO2  %", out _spo2);
            var row2 = UIFactory.Rect("VitalsRow2", bg.transform);
            UIFactory.Size(row2, 56);
            UIFactory.HLayout(row2, 8);
            _bpTile = VitalTile(row2, "BLOOD PRESSURE  mmHg", out _bp);
            _tempTile = VitalTile(row2, "TEMPERATURE  C", out _temp);

            // Next medication
            var med = UIFactory.Panel("NextMedication", bg.transform, Pal.Card);
            UIFactory.Size(med, 62);
            UIFactory.VLayout(med, 0, 12, 12, 6, 6);
            var ml = UIFactory.Label(med.transform, "NEXT MEDICATION", 11, Pal.Muted, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIFactory.Size(ml, 14);
            _nextMed = UIFactory.Label(med.transform, "-", 17, Pal.Text, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIFactory.Size(_nextMed, 21);
            _nextDose = UIFactory.Label(med.transform, "-", 13, Pal.Accent);
            UIFactory.Size(_nextDose, 16);

            _robotStatus = UIFactory.Label(bg.transform, "Robot: -", 13, Pal.Text);
            UIFactory.Size(_robotStatus, 18);

            // Buttons
            var btns = UIFactory.Rect("Buttons", bg.transform);
            UIFactory.Size(btns, 50);
            UIFactory.HLayout(btns, 10);
            _callBtn = UIFactory.Button(btns, "CALL THE ROBOT", Pal.Accent, Color.white, 16, CallRobot);
            UIFactory.Size(_callBtn, -1, -1, 1.6f);
            var stop = UIFactory.Button(btns, "STOP", Pal.Red, Color.white, 18, StopRobot);
            UIFactory.Size(stop, -1, -1, 1f);
        }

        private static Image VitalTile(Transform parent, string label, out Text value)
        {
            var tile = UIFactory.Panel("Tile_" + label, parent, Pal.Card);
            UIFactory.VLayout(tile, 0, 10, 10, 5, 5);
            var l = UIFactory.Label(tile.transform, label, 10, Pal.Muted, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIFactory.Size(l, 14);
            value = UIFactory.Label(tile.transform, "-", 24, Pal.Text, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIFactory.Size(value, 30);
            return tile;
        }

        // ------------------------------------------------------------------ Actions

        private void CallRobot()
        {
            var rec = Record;
            var next = rec?.NextPrescription;
            if (next == null)
            {
                EventLog.Log("PATIENT", "Robot called but no medication is due.", LogLevel.Warning);
                return;
            }
            if (!Robot) return;
            QnxLink.RequestMission(new MissionRequest
            {
                patientId = rec.id, boxId = next.boxId, medication = next.medication,
                dose = next.dose, requestedBy = "PATIENT"
            });
        }

        private void StopRobot()
        {
            QnxLink.EmergencyStop("PATIENT", "Stop requested by the patient");
        }

        // ------------------------------------------------------------------ Refresh

        protected override float RefreshInterval => 0.2f;

        protected override void Refresh()
        {
            var rec = Record;
            _title.text = $"BEDSIDE TABLET  -  {rec?.room}";
            _name.text = rec?.name ?? PatientId;
            _sub.text = $"{rec?.room}  -  ID {PatientId}";

            var v = Vitals;
            if (v)
            {
                bool blink = Mathf.PingPong(Time.unscaledTime * 3f, 1f) > 0.5f;
                SetVital(_hr, _hrTile, $"{v.HeartRate:0}", v.HeartRate > v.hrMax || v.HeartRate < v.hrMin, Pal.Green, blink);
                SetVital(_spo2, _spo2Tile, $"{v.SpO2:0}", v.SpO2 < v.spo2Min, Pal.Blue, blink);
                SetVital(_bp, _bpTile, $"{v.Systolic:0}/{v.Diastolic:0}", v.Systolic < v.sysMin || v.Systolic > v.sysMax, new Color(1f, 0.6f, 0.6f), blink);
                SetVital(_temp, _tempTile, $"{v.Temperature:0.0}", v.Temperature > v.tempMax, Pal.Orange, blink);
                SetChip(_statusChip, v.IsAbnormal ? "ALERT" : "STABLE", v.IsAbnormal ? Pal.Red : Pal.Green);
            }

            var next = Record?.NextPrescription;
            _nextMed.text = next != null ? next.medication : "All medications given";
            _nextDose.text = next != null ? $"{next.dose}   ({next.boxId})" : "";

            if (Robot)
            {
                var s = Robot.State;
                _robotStatus.text = $"Robot:  <color=#{UIFactory.Hex(StateColor(s))}>{FriendlyState(s)}</color>";
                _callBtn.interactable = s == RobotState.IDLE && next != null;
            }
        }

        private static void SetVital(Text t, Image tile, string value, bool alarm, Color normal, bool blink)
        {
            t.text = value;
            t.color = alarm ? Color.white : normal;
            tile.color = alarm ? (blink ? Pal.Red : new Color(0.45f, 0.1f, 0.12f)) : Pal.Card;
        }
    }
}
