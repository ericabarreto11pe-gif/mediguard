using System;
using System.Collections.Generic;
using MediGuard.Core;
using UnityEngine;

namespace MediGuard.Room
{
    /// <summary>
    /// Simulates the vital signs of ONE patient and drives the wall-mounted monitor of their room
    /// (numeric values + scrolling ECG trace). One instance per patient; instances register
    /// themselves and can be looked up with <see cref="For"/>.
    ///
    /// Values follow a smooth physiological drift (Perlin noise) around a per-patient baseline.
    /// A <see cref="Scenario"/> can push them towards abnormal values (vital signs alert demo).
    /// <see cref="IsAbnormal"/> is evaluated against fixed clinical thresholds.
    /// </summary>
    public class VitalsSimulator : MonoBehaviour
    {
        public enum Scenario { Normal, Tachycardia, Desaturation, Hypotension }

        private static readonly Dictionary<string, VitalsSimulator> _byPatient = new();
        public static IEnumerable<VitalsSimulator> All => _byPatient.Values;

        /// <summary>Simulator of the given patient (null if unknown).</summary>
        public static VitalsSimulator For(string patientId) =>
            patientId != null && _byPatient.TryGetValue(patientId, out var v) ? v : null;

        /// <summary>First patient currently in alarm (null if everyone is stable).</summary>
        public static VitalsSimulator FirstAlarm()
        {
            foreach (var v in _byPatient.Values) if (v.IsAbnormal) return v;
            return null;
        }

        [Header("Patient")]
        public PatientInfo patient;
        public Scenario scenario = Scenario.Normal;
        [Tooltip("How fast values move towards the scenario targets (per second).")]
        public float transitionSpeed = 0.35f;

        [Header("Baseline (healthy values of this patient)")]
        public float baseHeartRate = 72f;
        public float baseSpO2 = 98f;
        public float baseSystolic = 120f;
        public float baseDiastolic = 80f;
        public float baseTemperature = 36.8f;
        [Tooltip("Offset of the noise so each patient drifts differently.")]
        public float noiseSeed;

        [Header("Wall monitor (found automatically in the room if empty)")]
        public TextMesh hrText;
        public TextMesh spo2Text;
        public TextMesh bpText;
        public TextMesh tempText;
        public LineRenderer ecgLine;

        [Header("Alarm thresholds")]
        public float hrMin = 45f, hrMax = 120f;
        public float spo2Min = 90f;
        public float sysMin = 85f, sysMax = 170f;
        public float tempMax = 38.5f;

        // ------------------------------------------------------------------ Current values
        public float HeartRate { get; private set; } = 72f;
        public float SpO2 { get; private set; } = 98f;
        public float Systolic { get; private set; } = 120f;
        public float Diastolic { get; private set; } = 80f;
        public float Temperature { get; private set; } = 36.8f;

        public bool IsAbnormal { get; private set; }
        public string AlarmText { get; private set; } = "";
        public string PatientId => patient ? patient.patientId : "";
        public string RoomLabel => patient ? patient.room : "";

        /// <summary>(simulator, isAbnormal, description) raised when the alarm state of any patient changes.</summary>
        public static event Action<VitalsSimulator, bool, string> OnAnyAlarmChanged;

        private float _blend;               // 0 = baseline, 1 = scenario target
        private Scenario _lastScenario = Scenario.Tachycardia;
        private float _beatPhase;
        private float[] _ecg;
        private int _ecgCursor;
        private float _ecgAccumulator;

        private const int EcgPoints = 120;
        private const float EcgWidth = 0.25f, EcgLeft = -0.24f, EcgBaseY = 0.03f, EcgGain = 0.05f;

        private static readonly Color Green = new(0.2f, 1f, 0.3f);
        private static readonly Color Cyan = new(0.3f, 0.85f, 1f);
        private static readonly Color Pink = new(1f, 0.55f, 0.55f);
        private static readonly Color Yellow = new(1f, 0.9f, 0.4f);
        private static readonly Color AlarmRed = new(1f, 0.15f, 0.15f);

        private void Awake()
        {
            if (!patient) patient = GetComponentInParent<PatientInfo>();
            if (!patient) patient = GetComponentInChildren<PatientInfo>();
            AutoBindMonitor();
            _ecg = new float[EcgPoints];
            if (ecgLine)
            {
                ecgLine.positionCount = EcgPoints;
                ecgLine.useWorldSpace = false;
            }
            HeartRate = baseHeartRate; SpO2 = baseSpO2; Systolic = baseSystolic;
            Diastolic = baseDiastolic; Temperature = baseTemperature;
        }

        private void OnEnable() { if (patient) _byPatient[patient.patientId] = this; }
        private void OnDisable() { if (patient && For(patient.patientId) == this) _byPatient.Remove(patient.patientId); }

        /// <summary>Changes the clinical scenario (vital signs alert demo).</summary>
        public void SetScenario(Scenario s)
        {
            if (scenario == s) return;
            scenario = s;
            string who = patient ? $"{patient.fullName} ({patient.room})" : "patient";
            EventLog.Log("VITALS", s == Scenario.Normal ? $"{who}: vital signs returning to normal." : $"{who}: clinical scenario {s}.",
                         s == Scenario.Normal ? LogLevel.Info : LogLevel.Warning);
        }

        private void Update()
        {
            float t = Time.time + noiseSeed;

            // Blend between baseline and the scenario targets
            float goal = scenario == Scenario.Normal ? 0f : 1f;
            _blend = Mathf.MoveTowards(_blend, goal, transitionSpeed * Time.deltaTime);
            if (scenario != Scenario.Normal) _lastScenario = scenario;
            (Vector4 tgt, float tgtTemp) = ScenarioTarget(_lastScenario);

            // Baseline with slow physiological drift
            float n1 = Mathf.PerlinNoise(t * 0.15f, 1.1f) - 0.5f;
            float n2 = Mathf.PerlinNoise(t * 0.10f, 7.3f) - 0.5f;
            float n3 = Mathf.PerlinNoise(t * 0.05f, 3.7f) - 0.5f;
            var baseVals = new Vector4(baseHeartRate + n1 * 8f, baseSpO2 + n2 * 1.6f, baseSystolic + n3 * 8f, baseDiastolic + n3 * 5f);
            float baseTemp = baseTemperature + n3 * 0.3f;

            var v = Vector4.Lerp(baseVals, tgt + new Vector4(n1 * 6f, n2 * 1.5f, n3 * 6f, n3 * 4f), _blend);
            HeartRate = v.x;
            SpO2 = Mathf.Min(100f, v.y);
            Systolic = v.z;
            Diastolic = v.w;
            Temperature = Mathf.Lerp(baseTemp, tgtTemp, _blend);

            EvaluateAlarm();
            UpdateEcg();
            UpdateMonitor();
        }

        private static (Vector4, float) ScenarioTarget(Scenario s) => s switch
        {
            Scenario.Tachycardia  => (new Vector4(148f, 95f, 150f, 95f), 38.9f),
            Scenario.Desaturation => (new Vector4(112f, 84f, 128f, 82f), 37.4f),
            Scenario.Hypotension  => (new Vector4(125f, 94f, 78f, 45f), 36.5f),
            _                     => (new Vector4(72f, 98f, 120f, 80f), 36.8f),
        };

        private void EvaluateAlarm()
        {
            string reason = null;
            if (HeartRate > hrMax) reason = $"Tachycardia: HR {HeartRate:0} bpm";
            else if (HeartRate < hrMin) reason = $"Bradycardia: HR {HeartRate:0} bpm";
            else if (SpO2 < spo2Min) reason = $"Desaturation: SpO2 {SpO2:0}%";
            else if (Systolic < sysMin) reason = $"Hypotension: BP {Systolic:0}/{Diastolic:0}";
            else if (Systolic > sysMax) reason = $"Hypertension: BP {Systolic:0}/{Diastolic:0}";
            else if (Temperature > tempMax) reason = $"Fever: {Temperature:0.0} C";

            bool abnormal = reason != null;
            if (abnormal != IsAbnormal)
            {
                IsAbnormal = abnormal;
                AlarmText = reason ?? "";
                string who = patient ? $"{patient.fullName} ({patient.room})" : "patient";
                EventLog.Log("VITALS", abnormal ? $"ALARM {who} - {reason}" : $"{who}: vital signs back to normal.",
                             abnormal ? LogLevel.Error : LogLevel.Success);
                OnAnyAlarmChanged?.Invoke(this, abnormal, AlarmText);
            }
            else if (abnormal) AlarmText = reason;
        }

        // ------------------------------------------------------------------ ECG

        /// <summary>Synthetic ECG waveform for one beat, phase in [0, 1).</summary>
        private static float EcgWave(float ph)
        {
            float p = Gauss(ph, 0.12f, 0.025f) * 0.15f;              // P wave
            float q = -Gauss(ph, 0.30f, 0.008f) * 0.15f;             // Q
            float r = Gauss(ph, 0.33f, 0.010f) * 1.0f;               // R peak
            float s = -Gauss(ph, 0.36f, 0.010f) * 0.30f;             // S
            float tw = Gauss(ph, 0.58f, 0.050f) * 0.30f;             // T wave
            return p + q + r + s + tw;
        }

        private static float Gauss(float x, float mu, float sigma)
        {
            float d = (x - mu) / sigma;
            return Mathf.Exp(-0.5f * d * d);
        }

        /// <summary>Sweep-style ECG: a cursor writes new samples left to right with a small gap ahead of it.</summary>
        private void UpdateEcg()
        {
            if (!ecgLine) return;
            const float samplesPerSecond = 60f;
            _ecgAccumulator += Time.deltaTime * samplesPerSecond;
            while (_ecgAccumulator >= 1f)
            {
                _ecgAccumulator -= 1f;
                _beatPhase += HeartRate / 60f / samplesPerSecond;
                if (_beatPhase >= 1f) _beatPhase -= 1f;
                _ecg[_ecgCursor] = EcgWave(_beatPhase);
                _ecgCursor = (_ecgCursor + 1) % EcgPoints;
            }
            for (int i = 0; i < EcgPoints; i++)
            {
                // blank gap just after the cursor, like a real bedside monitor
                int dist = (i - _ecgCursor + EcgPoints) % EcgPoints;
                float y = dist < 4 ? 0f : _ecg[i];
                ecgLine.SetPosition(i, new Vector3(EcgLeft + EcgWidth * i / (EcgPoints - 1), EcgBaseY + y * EcgGain, 0f));
            }
        }

        // ------------------------------------------------------------------ Wall monitor

        private void UpdateMonitor()
        {
            bool blink = IsAbnormal && Mathf.PingPong(Time.time * 3f, 1f) > 0.5f;
            if (hrText)
            {
                hrText.text = $"HR   {HeartRate:0}";
                hrText.color = blink && (HeartRate > hrMax || HeartRate < hrMin) ? AlarmRed : Green;
            }
            if (spo2Text)
            {
                spo2Text.text = $"SpO2  {SpO2:0}%";
                spo2Text.color = blink && SpO2 < spo2Min ? AlarmRed : Cyan;
            }
            if (bpText)
            {
                bpText.text = $"BP {Systolic:0}/{Diastolic:0}";
                bpText.color = blink && (Systolic < sysMin || Systolic > sysMax) ? AlarmRed : Pink;
            }
            if (tempText)
            {
                tempText.text = $"T  {Temperature:0.0} C";
                tempText.color = blink && Temperature > tempMax ? AlarmRed : Yellow;
            }
        }

        /// <summary>Finds the monitor of the room this simulator belongs to.</summary>
        private void AutoBindMonitor()
        {
            var room = GetComponentInParent<RoomInfo>();
            var screen = room ? room.transform.Find("VitalsMonitor/ScreenContent") : null;
            if (!screen) return;
            if (!hrText) hrText = screen.Find("HR")?.GetComponent<TextMesh>();
            if (!spo2Text) spo2Text = screen.Find("SpO2")?.GetComponent<TextMesh>();
            if (!bpText) bpText = screen.Find("BP")?.GetComponent<TextMesh>();
            if (!tempText) tempText = screen.Find("Temp")?.GetComponent<TextMesh>();
            if (!ecgLine) ecgLine = screen.Find("ECGLine")?.GetComponent<LineRenderer>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _byPatient.Clear();
            OnAnyAlarmChanged = null;
        }
    }
}
