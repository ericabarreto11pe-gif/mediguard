using UnityEngine;

namespace MediGuard.Robot
{
    /// <summary>
    /// Robot status beacon.
    ///   Green  : steady, robot ready / idle
    ///   Orange : rotating, robot on a mission
    ///   Red    : fast flashing, safety stop (SAFE_STOP)
    /// Also drives the chassis LED strip so the state is visible from far away.
    /// </summary>
    public class BeaconLight : MonoBehaviour
    {
        [Tooltip("Beacon dome (emissive material).")]
        public Renderer dome;
        [Tooltip("Other glowing parts following the same color (LED strip...).")]
        public Renderer[] extraRenderers;
        [Tooltip("Point light lighting the surroundings.")]
        public Light glow;
        [Tooltip("Rotating spot inside the dome (beacon effect).")]
        public Transform rotator;
        public Light rotatorLight;

        public float rotateSpeed = 360f;
        public float emissionBoost = 4f;

        public BeaconMode Mode { get; private set; } = BeaconMode.Green;

        static readonly Color Green = new(0.15f, 1f, 0.3f);
        static readonly Color Orange = new(1f, 0.55f, 0.05f);
        static readonly Color Red = new(1f, 0.08f, 0.05f);
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        private MaterialPropertyBlock _mpb;

        public void SetMode(BeaconMode mode) => Mode = mode;

        public Color CurrentColor => Mode switch
        {
            BeaconMode.Orange => Orange,
            BeaconMode.Red => Red,
            _ => Green
        };

        private void Update()
        {
            _mpb ??= new MaterialPropertyBlock();
            Color c = CurrentColor;

            // Intensity per mode: steady, rotating, flashing
            float pulse = Mode switch
            {
                BeaconMode.Red => Mathf.PingPong(Time.time * 6f, 1f) > 0.5f ? 1f : 0.25f,
                BeaconMode.Orange => 0.75f + 0.25f * Mathf.Sin(Time.time * 8f),
                _ => 0.8f
            };

            _mpb.SetColor(BaseColorId, c);
            _mpb.SetColor(EmissionId, c * emissionBoost * pulse);
            if (dome) dome.SetPropertyBlock(_mpb);
            if (extraRenderers != null)
                foreach (var r in extraRenderers) if (r) r.SetPropertyBlock(_mpb);

            if (glow)
            {
                glow.color = c;
                glow.intensity = 0.6f * pulse;
            }
            if (rotator)
            {
                bool spin = Mode != BeaconMode.Green;
                if (spin) rotator.Rotate(0, rotateSpeed * Time.deltaTime, 0, Space.Self);
                if (rotatorLight)
                {
                    rotatorLight.enabled = spin;
                    rotatorLight.color = c;
                }
            }
        }
    }
}
