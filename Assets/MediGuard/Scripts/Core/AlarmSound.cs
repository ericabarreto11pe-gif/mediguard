using MediGuard.Robot;
using MediGuard.Room;
using UnityEngine;

namespace MediGuard.Core
{
    /// <summary>
    /// Audible alarms, synthesised in code (no audio asset needed):
    ///   - patient vital signs alarm: high-priority medical alarm pattern
    ///     (3 + 2 pulses, inspired by IEC 60601-1-8), looping while any patient is in alarm;
    ///   - robot SAFE_STOP: two-tone warning played when the robot enters a safety stop;
    ///   - resume: short rising "all clear" chime.
    /// </summary>
    public class AlarmSound : MonoBehaviour
    {
        public static AlarmSound Instance { get; private set; }

        [Range(0f, 1f)] public float volume = 0.6f;
        public bool muted;

        private const int Rate = 44100;
        private AudioSource _vitalsSource, _robotSource;
        private AudioClip _vitalsClip, _stopClip, _resumeClip;
        private MediGuardRobot _robot;

        private void Awake()
        {
            Instance = this;
            _vitalsSource = NewSource(true);
            _robotSource = NewSource(false);
            _vitalsClip = BuildVitalsAlarm();
            _stopClip = BuildTwoTone();
            _resumeClip = BuildChime();
            _vitalsSource.clip = _vitalsClip;
        }

        private void Start()
        {
            _robot = MediGuardRobot.Instance;
            if (_robot) _robot.OnStateChanged += OnRobotStateChanged;
        }

        private void OnDestroy()
        {
            if (_robot) _robot.OnStateChanged -= OnRobotStateChanged;
        }

        public void ToggleMute()
        {
            muted = !muted;
            EventLog.Log("UNITY", muted ? "Alarms muted." : "Alarms enabled.");
        }

        private void Update()
        {
            // The vital signs alarm loops as long as one patient is in alarm
            bool alarm = !muted && VitalsSimulator.FirstAlarm();
            if (alarm && !_vitalsSource.isPlaying) _vitalsSource.Play();
            else if (!alarm && _vitalsSource.isPlaying) _vitalsSource.Stop();
            _vitalsSource.volume = volume;
            _robotSource.volume = volume * 0.8f;
        }

        private void OnRobotStateChanged(RobotState from, RobotState to)
        {
            if (muted) return;
            if (to == RobotState.SAFE_STOP) _robotSource.PlayOneShot(_stopClip);
            else if (from == RobotState.SAFE_STOP) _robotSource.PlayOneShot(_resumeClip);
        }

        // ------------------------------------------------------------------ Synthesis

        private AudioSource NewSource(bool loop)
        {
            var s = gameObject.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.loop = loop;
            s.spatialBlend = 0f;     // 2D: the operator hears it wherever the camera is
            return s;
        }

        /// <summary>High-priority alarm: C5 E5 G5 - G5 C6, then a pause (the whole clip loops).</summary>
        private static AudioClip BuildVitalsAlarm()
        {
            float[] freqs = { 523.25f, 659.25f, 783.99f, 0f, 783.99f, 1046.5f };
            const float pulse = 0.14f, gap = 0.09f, groupGap = 0.25f, tail = 1.4f;
            float total = 0f;
            foreach (var f in freqs) total += f > 0 ? pulse + gap : groupGap;
            total += tail;
            var data = new float[(int)(total * Rate)];
            float t0 = 0f;
            foreach (var f in freqs)
            {
                if (f <= 0f) { t0 += groupGap; continue; }
                AddTone(data, t0, pulse, f, 0.45f, harmonics: true);
                t0 += pulse + gap;
            }
            return MakeClip("VitalsAlarm", data);
        }

        /// <summary>Robot safety stop: 3 alternating high / low tones.</summary>
        private static AudioClip BuildTwoTone()
        {
            var data = new float[(int)(1.2f * Rate)];
            for (int i = 0; i < 6; i++)
                AddTone(data, i * 0.19f, 0.17f, i % 2 == 0 ? 960f : 640f, 0.4f, harmonics: false);
            return MakeClip("SafeStopWarning", data);
        }

        /// <summary>Resume: short rising chime.</summary>
        private static AudioClip BuildChime()
        {
            var data = new float[(int)(0.6f * Rate)];
            AddTone(data, 0.00f, 0.18f, 659.25f, 0.3f, harmonics: true);
            AddTone(data, 0.16f, 0.35f, 987.77f, 0.3f, harmonics: true);
            return MakeClip("ResumeChime", data);
        }

        /// <summary>Adds a sine tone with soft attack / release (no clicks) to the buffer.</summary>
        private static void AddTone(float[] data, float start, float duration, float freq, float amp, bool harmonics)
        {
            int s0 = (int)(start * Rate), n = (int)(duration * Rate);
            const float fade = 0.012f;
            for (int i = 0; i < n && s0 + i < data.Length; i++)
            {
                float t = (float)i / Rate;
                float env = Mathf.Min(1f, t / fade) * Mathf.Min(1f, (duration - t) / fade);
                float w = Mathf.Sin(2f * Mathf.PI * freq * t);
                if (harmonics) w = 0.75f * w + 0.25f * Mathf.Sin(2f * Mathf.PI * freq * 2f * t);
                data[s0 + i] += amp * env * w;
            }
        }

        private static AudioClip MakeClip(string name, float[] data)
        {
            var clip = AudioClip.Create(name, data.Length, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
