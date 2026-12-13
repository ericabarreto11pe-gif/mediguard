using UnityEngine;

// MediGuard - articulated arm (rotation around Z, limited by min/max angles).
// Original script by the team; [MediGuard] marks the only additions.
//   E : rotate one way
//   A : rotate the other way
// RobotController disables this component when safety forbids arm motion,
// which freezes the arm at its current angle.
public class RobotArm : MonoBehaviour
{
    public float rotationSpeed = 60f;
    public float minAngle = -45f;
    public float maxAngle = 45f;

    private float currentAngle = 0f;

    // [MediGuard] read access for telemetry, and remote targets (e.g. a LOAD sequence).
    public float CurrentAngle => currentAngle;
    public bool IsManualInput { get; private set; }
    public bool HasRemoteTarget => remoteTarget.HasValue;
    private float? remoteTarget;

    // [MediGuard] start from the angle already set in the scene instead of snapping to 0.
    void Awake()
    {
        float z = transform.localEulerAngles.z;
        currentAngle = Mathf.Clamp(z > 180f ? z - 360f : z, minAngle, maxAngle);
    }

    // [MediGuard] move the arm to an angle without the keyboard.
    public void SetRemoteTarget(float angle)
    {
        remoteTarget = Mathf.Clamp(angle, minAngle, maxAngle);
    }

    public void CancelRemoteTarget()
    {
        remoteTarget = null;
    }

    void Update()
    {
        IsManualInput = false;

        if (Input.GetKey(KeyCode.E))
        {
            currentAngle += rotationSpeed * Time.deltaTime;
            IsManualInput = true;
        }

        if (Input.GetKey(KeyCode.A))
        {
            currentAngle -= rotationSpeed * Time.deltaTime;
            IsManualInput = true;
        }

        // [MediGuard] the keyboard always cancels a remote target.
        if (IsManualInput)
            remoteTarget = null;
        else if (remoteTarget.HasValue)
        {
            currentAngle = Mathf.MoveTowards(currentAngle, remoteTarget.Value, rotationSpeed * Time.deltaTime);
            if (Mathf.Approximately(currentAngle, remoteTarget.Value))
                remoteTarget = null;
        }

        currentAngle = Mathf.Clamp(
            currentAngle,
            minAngle,
            maxAngle
        );

        transform.localRotation =
            Quaternion.Euler(0, 0, currentAngle);
    }

    // [MediGuard] freezing the arm also cancels any pending remote motion.
    void OnDisable()
    {
        IsManualInput = false;
        remoteTarget = null;
    }
}
