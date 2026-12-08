using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Handles camera-like frustum vision, in-game cone visualization, and line-of-sight detection.
/// </summary>
public class GuardVision : MonoBehaviour
{
    [Header("Vision Cone")]
    [SerializeField, Range(1f, 179f)]
    private float horizontalViewAngle = 90f;
    [SerializeField, Range(1f, 179f)]
    private float verticalViewAngle = 60f;
    [SerializeField]
    private float viewRange = 100f;

    [Header("In-Game Vision Visuals")]
    [SerializeField]
    private Material visionMaterial;
    [SerializeField]
    private Color idleColor = new Color(1f, 0.92f, 0.016f, 0.25f);
    [SerializeField]
    private Color alertColor = new Color(1f, 0f, 0f, 0.35f);
    [SerializeField, Range(8, 120)]
    private int frustumSegments = 24;
    [SerializeField]
    private LayerMask visionObstacleMask = ~0;
    [Tooltip("Pulls the cone slightly back from walls to prevent Z-fighting flicker.")]
    [SerializeField, Min(0f)]
    private float wallOffset = 0.05f;
    [Tooltip("Caps the vertical half-height of the visual cone so it doesn't slice deep into the floor.")]
    [SerializeField, Min(0.05f)]
    private float maxVisualHalfHeight = 0.75f;
    [Tooltip("Smoothing speed when the cone expands past corners/bumpy walls (0 = instant).")]
    [SerializeField, Min(0f)]
    private float expandSmoothing = 18f;

    [Header("Optimization")]
    [Tooltip("Seconds between player detection checks (0 = every frame).")]
    [SerializeField, Min(0f)]
    private float detectionInterval = 0.1f;
    [Tooltip("Seconds between visual cone wall raycasts (0 = every frame).")]
    [SerializeField, Min(0f)]
    private float visualUpdateInterval = 0.033f;

    [Header("Debug")]
    [SerializeField]
    private bool debugDetection = true;

    private Transform playerTarget;
    private Mesh visionMesh;
    private Material runtimeMaterial;
    private bool isPlayerDetected;
    private string lastDebugReason;

    private readonly RaycastHit[] raycastHits = new RaycastHit[16];
    private readonly Plane[] frustumPlanes = new Plane[6];
    private readonly List<Vector3> samplePoints = new List<Vector3>(24);
    private Vector3[] frustumVertices;
    private int[] frustumTriangles;
    private float[] targetRayDistances;
    private float[] smoothedRayDistances;
    private int cachedSegmentCount = -1;
    private float detectionTimer;
    private float visualRaycastTimer;

    public Transform PlayerTarget => playerTarget;
    public bool IsPlayerDetected => isPlayerDetected;

    private void Start()
    {
        FindPlayerTarget();

        SetupVisionVisual();
    }

    /// <summary>
    /// Updates detection state and frustum visuals. Call once per frame from GuardMovement.
    /// </summary>
    public bool UpdateVision()
    {
        if (playerTarget == null)
        {
            FindPlayerTarget();
        }

        detectionTimer -= Time.deltaTime;
        if (detectionTimer <= 0f)
        {
            detectionTimer = detectionInterval;

            string failReason = null;
            bool detected = playerTarget != null && CanSeeTarget(playerTarget, out failReason);

            if (detected)
            {
                lastDebugReason = null;
            }
            else if (debugDetection)
            {
                string reason = playerTarget == null ? "playerTarget is null (missing 'Player' tag)" : failReason;
                if (reason != lastDebugReason)
                {
                    lastDebugReason = reason;
                    Debug.Log($"[GuardVision] Not detected: {reason}", this);
                }
            }

            if (detected != isPlayerDetected)
            {
                isPlayerDetected = detected;
                SetVisionColor(isPlayerDetected ? alertColor : idleColor);
            }
        }

        if (visionMesh != null)
        {
            UpdateFrustumMesh();
        }

        return isPlayerDetected;
    }

    public void ResetAlertState()
    {
        isPlayerDetected = false;
        lastDebugReason = null;
        detectionTimer = 0f;
        SetVisionColor(idleColor);
    }

    private void FindPlayerTarget()
    {
        GameObject player = GameObject.FindWithTag("Player");
        if (player != null)
        {
            playerTarget = player.transform;
            if (debugDetection)
            {
                Debug.Log($"[GuardVision] Found playerTarget '{player.name}' at {player.transform.position} (Guard at {transform.position})", this);
            }
        }
        else if (debugDetection)
        {
            Debug.LogWarning("[GuardVision] No active GameObject with tag 'Player' found!", this);
        }
    }

    private void OnValidate()
    {
        if (Application.isPlaying && visionMesh != null)
        {
            UpdateFrustumMesh();
        }
    }

    private void OnDestroy()
    {
        if (visionMesh != null)
        {
            Destroy(visionMesh);
        }

        if (runtimeMaterial != null)
        {
            Destroy(runtimeMaterial);
        }
    }

    private void SetupVisionVisual()
    {
        GameObject frustumObj = new GameObject("VisionFrustum");
        frustumObj.transform.SetParent(transform, false);

        // Counteract parent scale so the visual frustum matches unscaled CanSeeTarget and Gizmos viewRange.
        Vector3 parentScale = transform.lossyScale;
        frustumObj.transform.localScale = new Vector3(
            Mathf.Abs(parentScale.x) > 0.0001f ? 1f / parentScale.x : 1f,
            Mathf.Abs(parentScale.y) > 0.0001f ? 1f / parentScale.y : 1f,
            Mathf.Abs(parentScale.z) > 0.0001f ? 1f / parentScale.z : 1f
        );

        MeshFilter meshFilter = frustumObj.AddComponent<MeshFilter>();
        MeshRenderer meshRenderer = frustumObj.AddComponent<MeshRenderer>();
        meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;

        visionMesh = new Mesh { name = "GuardVisionFrustum" };
        visionMesh.MarkDynamic();
        UpdateFrustumMesh();
        meshFilter.sharedMesh = visionMesh;

        runtimeMaterial = CreateVisionMaterial();
        meshRenderer.sharedMaterial = runtimeMaterial;
        SetVisionColor(idleColor);
    }

    private Material CreateVisionMaterial()
    {
        if (visionMaterial != null)
        {
            return new Material(visionMaterial);
        }

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            shader = Shader.Find("Sprites/Default");
        }

        Material mat = new Material(shader);
        mat.SetFloat("_Surface", 1f);
        mat.SetFloat("_Blend", 0f);
        mat.SetFloat("_Cull", (float)CullMode.Off);
        mat.SetFloat("_ZWrite", 0f);
        mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.renderQueue = (int)RenderQueue.Transparent;
        return mat;
    }

    private void SetVisionColor(Color color)
    {
        if (runtimeMaterial == null)
        {
            return;
        }

        runtimeMaterial.color = color;
        if (runtimeMaterial.HasProperty("_BaseColor"))
        {
            runtimeMaterial.SetColor("_BaseColor", color);
        }
    }

    private void UpdateFrustumMesh()
    {
        float clampedH = Mathf.Clamp(horizontalViewAngle, 1f, 179f);
        float clampedV = Mathf.Clamp(verticalViewAngle, 1f, 179f);
        int segments = Mathf.Max(2, frustumSegments);

        int rayCount = segments + 1;
        int vertexCount = 1 + rayCount * 2;
        bool rebuildTopology = cachedSegmentCount != segments || frustumVertices == null || frustumVertices.Length != vertexCount;

        if (rebuildTopology)
        {
            cachedSegmentCount = segments;
            frustumVertices = new Vector3[vertexCount];
            targetRayDistances = new float[rayCount];
            smoothedRayDistances = new float[rayCount];
            // 4 pyramid sides only: Top fan, Bottom fan, Left cap, Right cap (no 5th base face).
            frustumTriangles = new int[(segments * 2 + 2) * 3];

            int tIdx = 0;
            for (int i = 0; i < segments; i++)
            {
                int topA = 1 + i * 2;
                int botA = topA + 1;
                int topB = topA + 2;
                int botB = topA + 3;

                // Top face
                frustumTriangles[tIdx++] = 0;
                frustumTriangles[tIdx++] = topA;
                frustumTriangles[tIdx++] = topB;

                // Bottom face
                frustumTriangles[tIdx++] = 0;
                frustumTriangles[tIdx++] = botB;
                frustumTriangles[tIdx++] = botA;
            }

            // Left side cap
            frustumTriangles[tIdx++] = 0;
            frustumTriangles[tIdx++] = 2;
            frustumTriangles[tIdx++] = 1;

            // Right side cap
            int lastTop = 1 + segments * 2;
            frustumTriangles[tIdx++] = 0;
            frustumTriangles[tIdx++] = lastTop;
            frustumTriangles[tIdx++] = lastTop + 1;

            visualRaycastTimer = 0f;
        }

        bool shouldRaycast = !Application.isPlaying || rebuildTopology;
        if (!shouldRaycast)
        {
            visualRaycastTimer -= Time.deltaTime;
            if (visualRaycastTimer <= 0f)
            {
                visualRaycastTimer = visualUpdateInterval;
                shouldRaycast = true;
            }
        }

        float tanHalfV = Mathf.Tan(clampedV * 0.5f * Mathf.Deg2Rad);
        float expandFactor = expandSmoothing > 0f && Application.isPlaying
            ? 1f - Mathf.Exp(-expandSmoothing * Time.deltaTime)
            : 1f;
        frustumVertices[0] = Vector3.zero;

        for (int i = 0; i <= segments; i++)
        {
            float t = (float)i / segments;
            float angleRad = Mathf.Lerp(-clampedH * 0.5f, clampedH * 0.5f, t) * Mathf.Deg2Rad;
            Vector3 localDir = new Vector3(Mathf.Sin(angleRad), 0f, Mathf.Cos(angleRad));

            if (shouldRaycast)
            {
                Vector3 worldDir = transform.rotation * localDir;
                targetRayDistances[i] = GetVisionRayDistance(worldDir, viewRange);
            }

            float targetDist = targetRayDistances[i];
            if (rebuildTopology || !Application.isPlaying)
            {
                smoothedRayDistances[i] = targetDist;
            }
            else if (targetDist < smoothedRayDistances[i])
            {
                // Snap inward immediately so the cone never clips into a wall.
                smoothedRayDistances[i] = targetDist;
            }
            else
            {
                // Smooth outward expansion to eliminate strobing on bumpy/segmented walls.
                smoothedRayDistances[i] = Mathf.Lerp(smoothedRayDistances[i], targetDist, expandFactor);
            }

            float dist = smoothedRayDistances[i];
            float x = localDir.x * dist;
            float z = localDir.z * dist;
            float halfY = Mathf.Min(tanHalfV * z, maxVisualHalfHeight);

            int topIndex = 1 + i * 2;
            frustumVertices[topIndex] = new Vector3(x, halfY, z);
            frustumVertices[topIndex + 1] = new Vector3(x, -halfY, z);
        }

        visionMesh.Clear();
        visionMesh.vertices = frustumVertices;
        visionMesh.triangles = frustumTriangles;
        visionMesh.RecalculateNormals();
        visionMesh.RecalculateBounds();
    }

    private float GetVisionRayDistance(Vector3 worldDir, float maxDist)
    {
        int hitCount = Physics.RaycastNonAlloc(transform.position, worldDir, raycastHits, maxDist, visionObstacleMask, QueryTriggerInteraction.Ignore);
        float closestDist = maxDist;
        bool hitWall = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = raycastHits[i];
            if (hit.transform.root == transform.root)
            {
                continue;
            }

            if (playerTarget != null && hit.transform.IsChildOf(playerTarget))
            {
                continue;
            }

            if (hit.distance < closestDist)
            {
                closestDist = hit.distance;
                hitWall = true;
            }
        }

        return hitWall ? Mathf.Max(0.02f, closestDist - wallOffset) : maxDist;
    }

    public bool CanSeeTarget(Transform target) => CanSeeTarget(target, out _);

    public bool CanSeeTarget(Transform target, out string failReason)
    {
        Collider[] colliders = target.GetComponentsInChildren<Collider>();
        Bounds targetBounds = GetTargetBounds(target, colliders);

        Vector3 closestToGuard = targetBounds.ClosestPoint(transform.position);
        if ((closestToGuard - transform.position).sqrMagnitude > viewRange * viewRange)
        {
            float dist = Vector3.Distance(transform.position, closestToGuard);
            failReason = $"Out of range (dist={dist:F2} > viewRange={viewRange:F2}, target='{target.name}' at {target.position})";
            return false;
        }

        float clampedV = Mathf.Clamp(verticalViewAngle, 1f, 179f);
        float clampedH = Mathf.Clamp(horizontalViewAngle, 1f, 179f);
        float aspect = Mathf.Tan(clampedH * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(clampedV * 0.5f * Mathf.Deg2Rad);

        // Guard faces +Z, while Matrix4x4.Perspective expects -Z forward.
        Matrix4x4 localToWorld = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        Matrix4x4 viewMatrix = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * localToWorld.inverse;
        Matrix4x4 projMatrix = Matrix4x4.Perspective(clampedV, aspect, 0.01f, viewRange);
        GeometryUtility.CalculateFrustumPlanes(projMatrix * viewMatrix, frustumPlanes);

        if (!GeometryUtility.TestPlanesAABB(frustumPlanes, targetBounds))
        {
            Vector3 localDir = transform.InverseTransformDirection((targetBounds.center - transform.position).normalized);
            float hAngle = Mathf.Atan2(Mathf.Abs(localDir.x), Mathf.Max(localDir.z, 0.0001f)) * Mathf.Rad2Deg;
            float vAngle = Mathf.Atan2(Mathf.Abs(localDir.y), Mathf.Max(localDir.z, 0.0001f)) * Mathf.Rad2Deg;
            failReason = localDir.z <= 0f
                ? $"Behind guard (localDir.z={localDir.z:F2})"
                : $"Outside cone (h={hAngle:F1}°/{clampedH * 0.5f:F1}°, v={vAngle:F1}°/{clampedV * 0.5f:F1}°)";
            return false;
        }

        PopulateSamplePoints(target, targetBounds, colliders);

        string lastBlockedReason = null;
        bool anyPointInCone = false;

        for (int i = 0; i < samplePoints.Count; i++)
        {
            Vector3 point = samplePoints[i];
            if (!IsPointInCone(point, clampedH, clampedV))
            {
                continue;
            }

            anyPointInCone = true;

            if (debugDetection)
            {
                Debug.DrawLine(transform.position, point, Color.magenta);
            }

            if (IsLineOfSightClear(transform.position, point, target, out string blockedReason))
            {
                failReason = null;
                return true;
            }

            lastBlockedReason = blockedReason;
        }

        failReason = anyPointInCone
            ? lastBlockedReason
            : "Bounds overlapped cone, but no sampled collider point was inside cone";
        return false;
    }

    private Bounds GetTargetBounds(Transform target, Collider[] colliders)
    {
        bool hasBounds = false;
        Bounds combined = default;

        for (int i = 0; i < colliders.Length; i++)
        {
            Collider col = colliders[i];
            if (!col.enabled || col.isTrigger)
            {
                continue;
            }

            if (!hasBounds)
            {
                combined = col.bounds;
                hasBounds = true;
            }
            else
            {
                combined.Encapsulate(col.bounds);
            }
        }

        if (hasBounds)
        {
            return combined;
        }

        Renderer[] renderers = target.GetComponentsInChildren<Renderer>();
        for (int i = 0; i < renderers.Length; i++)
        {
            if (!renderers[i].enabled)
            {
                continue;
            }

            if (!hasBounds)
            {
                combined = renderers[i].bounds;
                hasBounds = true;
            }
            else
            {
                combined.Encapsulate(renderers[i].bounds);
            }
        }

        return hasBounds ? combined : new Bounds(target.position, Vector3.zero);
    }

    private void PopulateSamplePoints(Transform target, Bounds bounds, Collider[] colliders)
    {
        samplePoints.Clear();

        Vector3 center = bounds.center;
        Vector3 ext = bounds.extents;

        // Forward-ray projection catches cases where a large/close target straddles the cone without any corner inside it.
        float forwardDist = Mathf.Clamp(Vector3.Dot(center - transform.position, transform.forward), 0.05f, viewRange);
        Vector3 forwardProbe = transform.position + transform.forward * forwardDist;

        AddClampedSamplePoint(center, colliders);
        AddClampedSamplePoint(forwardProbe, colliders);
        AddClampedSamplePoint(target.position, colliders);

        AddClampedSamplePoint(center + new Vector3( ext.x, 0f, 0f), colliders);
        AddClampedSamplePoint(center + new Vector3(-ext.x, 0f, 0f), colliders);
        AddClampedSamplePoint(center + new Vector3(0f,  ext.y, 0f), colliders);
        AddClampedSamplePoint(center + new Vector3(0f, -ext.y, 0f), colliders);
        AddClampedSamplePoint(center + new Vector3(0f, 0f,  ext.z), colliders);
        AddClampedSamplePoint(center + new Vector3(0f, 0f, -ext.z), colliders);

        for (int sx = -1; sx <= 1; sx += 2)
        {
            for (int sy = -1; sy <= 1; sy += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    AddClampedSamplePoint(center + new Vector3(ext.x * sx, ext.y * sy, ext.z * sz), colliders);
                }
            }
        }
    }

    private void AddClampedSamplePoint(Vector3 point, Collider[] colliders)
    {
        Vector3 best = point;
        float bestSqrDist = float.MaxValue;
        bool foundCollider = false;

        for (int i = 0; i < colliders.Length; i++)
        {
            Collider col = colliders[i];
            if (!col.enabled || col.isTrigger)
            {
                continue;
            }

            Vector3 closest = col.ClosestPoint(point);
            float sqrDist = (closest - point).sqrMagnitude;
            if (!foundCollider || sqrDist < bestSqrDist)
            {
                bestSqrDist = sqrDist;
                best = closest;
                foundCollider = true;
            }
        }

        samplePoints.Add(best);
    }

    private bool IsPointInCone(Vector3 worldPoint, float clampedH, float clampedV)
    {
        Vector3 toPoint = worldPoint - transform.position;
        if (toPoint.sqrMagnitude > viewRange * viewRange)
        {
            return false;
        }

        if (toPoint.sqrMagnitude < 0.0001f)
        {
            return true;
        }

        Vector3 localDir = transform.InverseTransformDirection(toPoint.normalized);
        if (localDir.z <= 0f)
        {
            return false;
        }

        float hAngle = Mathf.Atan2(Mathf.Abs(localDir.x), localDir.z) * Mathf.Rad2Deg;
        float vAngle = Mathf.Atan2(Mathf.Abs(localDir.y), localDir.z) * Mathf.Rad2Deg;
        return hAngle <= clampedH * 0.5f && vAngle <= clampedV * 0.5f;
    }

    private bool IsLineOfSightClear(Vector3 origin, Vector3 targetPoint, Transform target, out string blockedReason)
    {
        Vector3 toPoint = targetPoint - origin;
        float dist = toPoint.magnitude;
        if (dist <= 0.001f)
        {
            blockedReason = null;
            return true;
        }

        int hitCount = Physics.RaycastNonAlloc(origin, toPoint / dist, raycastHits, dist, ~0, QueryTriggerInteraction.Ignore);
        float closestDist = float.MaxValue;
        RaycastHit closestHit = default;
        bool hasHit = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = raycastHits[i];
            if (hit.transform.root == transform.root)
            {
                continue;
            }

            if (hit.distance < closestDist)
            {
                closestDist = hit.distance;
                closestHit = hit;
                hasHit = true;
            }
        }

        if (!hasHit || closestHit.transform == target || closestHit.transform.root == target.root)
        {
            blockedReason = null;
            return true;
        }

        blockedReason = $"Raycast blocked by '{closestHit.collider.name}' (layer='{LayerMask.LayerToName(closestHit.collider.gameObject.layer)}', root='{closestHit.transform.root.name}') at dist={closestHit.distance:F2}";
        return false;
    }

    private void OnDrawGizmos()
    {
        bool targetDetected = Application.isPlaying && playerTarget != null && isPlayerDetected;
        Gizmos.color = targetDetected ? Color.red : Color.yellow;

        float clampedV = Mathf.Clamp(verticalViewAngle, 1f, 179f);
        float clampedH = Mathf.Clamp(horizontalViewAngle, 1f, 179f);
        float aspect = Mathf.Tan(clampedH * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(clampedV * 0.5f * Mathf.Deg2Rad);

        Matrix4x4 previousMatrix = Gizmos.matrix;
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        Gizmos.DrawFrustum(Vector3.zero, clampedV, viewRange, 0f, aspect);
        Gizmos.matrix = previousMatrix;

        if (playerTarget != null)
        {
            Gizmos.color = targetDetected ? Color.red : Color.cyan;
            Gizmos.DrawLine(transform.position, playerTarget.position);
            Gizmos.DrawWireSphere(playerTarget.position, 0.5f);
        }
    }
}
