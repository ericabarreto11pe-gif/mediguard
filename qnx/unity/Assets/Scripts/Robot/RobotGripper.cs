using System;
using UnityEngine;

// MediGuard - two-finger gripper that grabs the MedicalBox (2D physics).
// Original script by the team, translated to English; [MediGuard] marks the additions.
//   Space : open / close. Closing grabs the nearest "MedicalBox" in range,
//           opening releases it.
// The held object is parented to gripPoint so it travels with the robot.
public class RobotGripper : MonoBehaviour
{
    [Header("Gripper fingers")]
    public Transform leftFinger;
    public Transform rightFinger;
    public Transform gripPoint;

    [Header("Distances and speed")]
    public float openDistance = 0.17f;
    public float closedDistance = 0.04f;
    public float speed = 6f;
    public float grabRadius = 3.5f;
    public Vector3 fallbackGrabLocalPos = new Vector3(0f, 0.3f, 0f);

    [Header("Target tag")]
    public string targetTag = "MedicalBox";

    // [MediGuard] set by RobotController: when true the Space key is ignored.
    // A held object stays held (the gripper never opens on its own in SAFE_HOLD).
    [HideInInspector] public bool manipulationLocked;

    // [MediGuard] events for the payload sensor and the dashboard.
    public event Action<GameObject> OnGrabbed;
    /// <summary>bool = intentional (operator or QNX RELEASE) / false = lost from the gripper.</summary>
    public event Action<GameObject, bool> OnReleased;

    private bool isOpen = true;
    private GameObject targetObject;
    private GameObject grabbedObject;

    private float leftInitialY;
    private float rightInitialY;
    private float leftInitialZ;
    private float rightInitialZ;

    // [MediGuard] read-only state for telemetry.
    public bool IsOpen => isOpen;
    public bool IsHolding => grabbedObject != null;
    public GameObject HeldObject => grabbedObject;
    public Transform HoldPoint => gripPoint != null ? gripPoint : transform;

    void Start()
    {
        if (leftFinger != null)
        {
            leftInitialY = leftFinger.localPosition.y;
            leftInitialZ = leftFinger.localPosition.z;
        }

        if (rightFinger != null)
        {
            rightInitialY = rightFinger.localPosition.y;
            rightInitialZ = rightFinger.localPosition.z;
        }
    }

    void Update()
    {
        if (leftFinger == null || rightFinger == null)
            return;

        if (Input.GetKeyDown(KeyCode.Space) && !manipulationLocked)
        {
            if (isOpen)
                Close();
            else
                Open();
        }

        float target = isOpen ? openDistance : closedDistance;

        Vector3 leftTarget = new Vector3(-target, leftInitialY, leftInitialZ);
        Vector3 rightTarget = new Vector3(target, rightInitialY, rightInitialZ);

        leftFinger.localPosition = Vector3.Lerp(
            leftFinger.localPosition,
            leftTarget,
            Time.deltaTime * speed
        );

        rightFinger.localPosition = Vector3.Lerp(
            rightFinger.localPosition,
            rightTarget,
            Time.deltaTime * speed
        );
    }

    // [MediGuard] public entry points used by RobotController (LOAD / RELEASE / REGRIP).
    /// <summary>Closes the fingers and grabs the nearest target. Returns true if something is held.</summary>
    public bool Close()
    {
        isOpen = false;
        TryGrabObject();
        return grabbedObject != null;
    }

    /// <summary>Opens the fingers and releases the held object on purpose.</summary>
    public void Open()
    {
        isOpen = true;
        ReleaseObject(true);
    }

    /// <summary>
    /// Puts a given object in the gripper whatever the distance (LOAD at the pharmacy,
    /// or REGRIP after staff put the package back). Returns true if held.
    /// </summary>
    public bool ForceGrab(GameObject obj)
    {
        if (obj == null) return false;
        if (grabbedObject != null && grabbedObject != obj) ReleaseObject(true);
        if (grabbedObject == obj) return true;
        isOpen = false;
        targetObject = obj;
        TryGrabObject();
        return grabbedObject == obj;
    }

    /// <summary>Fault injection: the object slips out although the fingers stay closed.</summary>
    public void ForceDrop()
    {
        ReleaseObject(false);
    }

    void OnTriggerEnter2D(Collider2D other)
    {
        if (grabbedObject == null && other.CompareTag(targetTag))
            targetObject = other.gameObject;
    }

    void OnTriggerExit2D(Collider2D other)
    {
        if (other.gameObject == targetObject)
            targetObject = null;
    }

    private GameObject FindNearbyTarget()
    {
        Vector2 origin = gripPoint != null ? (Vector2)gripPoint.position : (Vector2)transform.position;
        Collider2D[] hits = Physics2D.OverlapCircleAll(origin, grabRadius);

        GameObject closest = null;
        float bestDist = float.MaxValue;

        foreach (Collider2D hit in hits)
        {
            if (hit == null)
                continue;

            bool matchesTag = false;
            try { matchesTag = hit.CompareTag(targetTag); } catch { matchesTag = false; }

            if (!matchesTag && hit.gameObject.name != "MedicalBox")
                continue;

            float d = Vector2.Distance(origin, hit.transform.position);
            if (d < bestDist)
            {
                bestDist = d;
                closest = hit.gameObject;
            }
        }

        if (closest == null)
        {
            GameObject byName = GameObject.Find("MedicalBox");
            if (byName != null)
            {
                float dist = Vector2.Distance(origin, byName.transform.position);
                if (dist <= grabRadius)
                    closest = byName;
            }
        }

        return closest;
    }

    void TryGrabObject()
    {
        if (grabbedObject != null)
            return;

        GameObject candidate = targetObject != null ? targetObject : FindNearbyTarget();
        if (candidate == null)
            return;

        grabbedObject = candidate;
        targetObject = null;

        Rigidbody2D rb = grabbedObject.GetComponent<Rigidbody2D>();
        if (rb != null)
        {
            rb.linearVelocity = Vector2.zero;
            rb.angularVelocity = 0f;
            rb.simulated = false;
        }

        if (gripPoint != null)
        {
            grabbedObject.transform.SetParent(gripPoint);
            grabbedObject.transform.localPosition = Vector3.zero;
        }
        else
        {
            grabbedObject.transform.SetParent(transform);
            grabbedObject.transform.localPosition = fallbackGrabLocalPos;
        }

        OnGrabbed?.Invoke(grabbedObject); // [MediGuard]
    }

    void ReleaseObject(bool intentional)
    {
        if (grabbedObject == null)
            return;

        GameObject released = grabbedObject;
        grabbedObject.transform.SetParent(null);

        Rigidbody2D rb = grabbedObject.GetComponent<Rigidbody2D>();
        if (rb != null)
            rb.simulated = true;

        grabbedObject = null;
        OnReleased?.Invoke(released, intentional); // [MediGuard]
    }
}
