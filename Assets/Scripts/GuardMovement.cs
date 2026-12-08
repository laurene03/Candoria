using UnityEngine;

/// <summary>
/// Controls guard circular patrol, player chase on detection, and player kill/respawn.
/// </summary>
[RequireComponent(typeof(GuardVision))]
public class GuardMovement : MonoBehaviour
{
    [Header("Circular Patrol")]
    [Tooltip("If true (and Patrol Center Target is empty), the guard patrols around its starting position.")]
    [SerializeField]
    private bool useStartPositionAsCenter = true;
    [Tooltip("Optional Transform to use as the circle center. Overrides Patrol Center Point.")]
    [SerializeField]
    private Transform patrolCenterTarget;
    [SerializeField]
    private Vector3 patrolCenterPoint;
    [SerializeField, Min(0f)]
    private float patrolRadius = 5f;
    [SerializeField, Min(0f)]
    private float patrolSpeed = 3.5f;
    [SerializeField]
    private bool clockwise = true;
    [SerializeField, Min(0f)]
    private float turnSpeed = 360f;
    [Tooltip("Rotation speed (deg/s) when Patrol Radius is 0.")]
    [SerializeField]
    private float inPlaceRotationSpeed = 100f;

    [Header("Chase & Kill")]
    [SerializeField, Min(0f)]
    private float chaseSpeed = 7f;
    [SerializeField, Min(0.1f)]
    private float killDistance = 1.5f;
    [Tooltip("How long the guard keeps chasing after losing sight before returning to patrol.")]
    [SerializeField, Min(0f)]
    private float chaseGraceTime = 1f;

    [Header("Player Respawn")]
    [Tooltip("Optional spawn point. If empty, the player's starting position at game start is used.")]
    [SerializeField]
    private Transform playerSpawnPoint;

    private GuardVision vision;
    private float patrolAngleRad;
    private float lostSightTimer;
    private bool isChasing;

    private bool hasSavedSpawn;
    private Vector3 savedSpawnPosition;
    private Quaternion savedSpawnRotation;

    private Vector3 PatrolCenter => patrolCenterTarget != null ? patrolCenterTarget.position : patrolCenterPoint;

    private void Awake()
    {
        if (!TryGetComponent(out vision))
        {
            vision = gameObject.AddComponent<GuardVision>();
        }
    }

    private void Start()
    {
        if (patrolCenterTarget == null && useStartPositionAsCenter)
        {
            patrolCenterPoint = transform.position;
        }

        Vector3 offset = transform.position - PatrolCenter;
        patrolAngleRad = offset.sqrMagnitude > 0.0001f ? Mathf.Atan2(offset.z, offset.x) : 0f;
        TryCacheInitialSpawn();
    }

    private void Update()
    {
        TryCacheInitialSpawn();

        bool detected = vision.UpdateVision();
        Transform target = vision.PlayerTarget;

        if (detected && target != null)
        {
            isChasing = true;
            lostSightTimer = 0f;
        }
        else if (isChasing)
        {
            lostSightTimer += Time.deltaTime;
            if (lostSightTimer >= chaseGraceTime || target == null)
            {
                isChasing = false;
            }
        }

        if (isChasing && target != null)
        {
            ChaseTarget(target);
        }
        else
        {
            PatrolCircle();
        }
    }

    private void PatrolCircle()
    {
        Vector3 center = PatrolCenter;

        if (patrolRadius <= 0.01f)
        {
            transform.position = new Vector3(center.x, transform.position.y, center.z);
            float sign = clockwise ? 1f : -1f;
            transform.Rotate(Vector3.up * (inPlaceRotationSpeed * sign * Time.deltaTime));
            return;
        }

        Vector3 targetPoint = GetCirclePoint(center, patrolAngleRad);
        float distToCircle = Vector3.Distance(
            new Vector3(transform.position.x, 0f, transform.position.z),
            new Vector3(targetPoint.x, 0f, targetPoint.z));

        // If returning from a chase, walk back to the circle first before advancing along it.
        if (distToCircle > 0.25f)
        {
            MoveAndFace(targetPoint, patrolSpeed);
            return;
        }

        float directionSign = clockwise ? -1f : 1f;
        float angularSpeed = (patrolSpeed / patrolRadius) * directionSign;
        patrolAngleRad += angularSpeed * Time.deltaTime;

        Vector3 nextPoint = GetCirclePoint(center, patrolAngleRad);
        Vector3 tangentDir = new Vector3(nextPoint.x - transform.position.x, 0f, nextPoint.z - transform.position.z);

        transform.position = nextPoint;
        RotateToward(tangentDir);
    }

    private void ChaseTarget(Transform target)
    {
        Vector3 targetPos = new Vector3(target.position.x, transform.position.y, target.position.z);
        MoveAndFace(targetPos, chaseSpeed);

        float distToPlayer = Vector3.Distance(transform.position, target.position);
        if (distToPlayer <= killDistance)
        {
            KillAndRespawnPlayer(target);
        }
    }

    private void MoveAndFace(Vector3 destination, float speed)
    {
        Vector3 flatDest = new Vector3(destination.x, transform.position.y, destination.z);
        Vector3 moveDir = flatDest - transform.position;
        moveDir.y = 0f;

        if (moveDir.sqrMagnitude > 0.0001f)
        {
            transform.position = Vector3.MoveTowards(transform.position, flatDest, speed * Time.deltaTime);
            RotateToward(moveDir);
        }
    }

    private void RotateToward(Vector3 flatDirection)
    {
        flatDirection.y = 0f;
        if (flatDirection.sqrMagnitude < 0.0001f)
        {
            return;
        }

        Quaternion targetRot = Quaternion.LookRotation(flatDirection.normalized, Vector3.up);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRot, turnSpeed * Time.deltaTime);
    }

    private Vector3 GetCirclePoint(Vector3 center, float angleRad)
    {
        return new Vector3(
            center.x + Mathf.Cos(angleRad) * patrolRadius,
            transform.position.y,
            center.z + Mathf.Sin(angleRad) * patrolRadius);
    }

    private void TryCacheInitialSpawn()
    {
        if (hasSavedSpawn || vision.PlayerTarget == null)
        {
            return;
        }

        savedSpawnPosition = vision.PlayerTarget.position;
        savedSpawnRotation = vision.PlayerTarget.rotation;
        hasSavedSpawn = true;
    }

    private void KillAndRespawnPlayer(Transform player)
    {
        Vector3 spawnPos = playerSpawnPoint != null ? playerSpawnPoint.position : savedSpawnPosition;
        Quaternion spawnRot = playerSpawnPoint != null ? playerSpawnPoint.rotation : savedSpawnRotation;

        if (player.TryGetComponent(out CharacterController cc))
        {
            bool wasEnabled = cc.enabled;
            cc.enabled = false;
            player.SetPositionAndRotation(spawnPos, spawnRot);
            cc.enabled = wasEnabled;
        }
        else
        {
            player.SetPositionAndRotation(spawnPos, spawnRot);
            if (player.TryGetComponent(out Rigidbody rb) && !rb.isKinematic)
            {
                rb.Sleep();
            }
        }

        Physics.SyncTransforms();

        isChasing = false;
        lostSightTimer = 0f;
        vision.ResetAlertState();

        Vector3 offset = transform.position - PatrolCenter;
        patrolAngleRad = Mathf.Atan2(offset.z, offset.x);

        Debug.Log($"[GuardMovement] Player caught! Respawned at {spawnPos}.", this);
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (isChasing && vision.PlayerTarget != null && collision.transform.root == vision.PlayerTarget.root)
        {
            KillAndRespawnPlayer(vision.PlayerTarget);
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        if (isChasing && vision.PlayerTarget != null && other.transform.root == vision.PlayerTarget.root)
        {
            KillAndRespawnPlayer(vision.PlayerTarget);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Vector3 center = (!Application.isPlaying && patrolCenterTarget == null && useStartPositionAsCenter)
            ? transform.position
            : PatrolCenter;
        float y = transform.position.y;

        Gizmos.color = Color.green;
        Gizmos.DrawSphere(new Vector3(center.x, y, center.z), 0.25f);

        if (patrolRadius > 0.01f)
        {
            const int segments = 48;
            Vector3 prev = new Vector3(center.x + patrolRadius, y, center.z);
            for (int i = 1; i <= segments; i++)
            {
                float angle = (i / (float)segments) * Mathf.PI * 2f;
                Vector3 next = new Vector3(
                    center.x + Mathf.Cos(angle) * patrolRadius,
                    y,
                    center.z + Mathf.Sin(angle) * patrolRadius);
                Gizmos.DrawLine(prev, next);
                prev = next;
            }
        }

        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, killDistance);
    }
}
