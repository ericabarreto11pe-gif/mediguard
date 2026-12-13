using UnityEngine;

// MediGuard - manual driving of the mobile robot (top-down 2D view).
// Original script by the team; [MediGuard] marks the only additions.
//   Z / W / Up arrow    : forward
//   S / Down arrow      : backward
//   Q / Left arrow      : turn left
//   D / Right arrow     : turn right
// RobotController disables this component whenever safety forbids motion,
// so the robot stops instantly (it has no inertia).
public class RobotMovement : MonoBehaviour
{
    public float speed = 3f;
    public float rotationSpeed = 180f;

    // [MediGuard] speed multiplier imposed by safety / QNX (0..1), set by RobotController.
    [HideInInspector] public float speedFactor = 1f;

    // [MediGuard] true during frames where a driving key is pressed (read by RobotController).
    public bool IsManualInput { get; private set; }

    void Update()
    {
        float move = 0f;
        float turn = 0f;

        if (Input.GetKey(KeyCode.Z) || Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow))
            move = 1f;

        if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow))
            move = -1f;

        // [MediGuard] KeyCode.A removed here: A is the arm key in RobotArm, and
        // pressing it used to turn the robot and move the arm at the same time.
        if (Input.GetKey(KeyCode.Q) || Input.GetKey(KeyCode.LeftArrow))
            turn = 1f;

        if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow))
            turn = -1f;

        IsManualInput = move != 0f || turn != 0f;

        transform.Translate(Vector3.up * move * speed * speedFactor * Time.deltaTime);
        transform.Rotate(Vector3.forward * turn * rotationSpeed * speedFactor * Time.deltaTime);
    }

    // [MediGuard] a disabled component must not report stale input.
    void OnDisable()
    {
        IsManualInput = false;
    }
}
