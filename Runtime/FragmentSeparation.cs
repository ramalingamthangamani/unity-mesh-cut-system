using UnityEngine;

namespace MeshCutSystem
{
    /// <summary>One sample of a separating piece, relative to where it was cut free.</summary>
    public readonly struct FragmentSeparationPose
    {
        /// <summary>World displacement of the piece's visual centre from its resting place.</summary>
        public readonly Vector3    Offset;
        /// <summary>World rotation applied about the piece's visual centre.</summary>
        public readonly Quaternion Turn;
        /// <summary>Uniform scale factor, 1 = as cut, 0 = gone.</summary>
        public readonly float      Scale;
        /// <summary>True once the motion has run its course.</summary>
        public readonly bool       Finished;

        public FragmentSeparationPose(Vector3 offset, Quaternion turn, float scale, bool finished)
        {
            Offset = offset; Turn = turn; Scale = scale; Finished = finished;
        }
    }

    /// <summary>
    /// The separation motion as PURE functions, so the shape of it is provable without playing a
    /// cut (see <c>FragmentSeparationTests</c>).
    /// </summary>
    public static class FragmentSeparationPath
    {
        /// <summary>Below this (metres) a piece is treated as lying ON the cut plane.</summary>
        public const float OnPlaneTolerance = 0.001f;

        /// <summary>
        /// The direction that leads OFF the resected surface: the cut normal, signed so it points to
        /// the side of the plane the piece lies on.
        ///
        /// ⚠ <b>The sign comes from the PIECE, not the normal.</b> A plane's normal is whatever axis
        /// the block was authored with, and the femur's 4-in-1 slots point theirs every which way;
        /// lifting along the raw normal sends half the offcuts INTO the bone. A piece that sits on
        /// the plane itself (a sliver) asks <paramref name="keptCentre"/> instead and goes away from it.
        /// </summary>
        public static Vector3 SeparationDirection(Vector3 planePoint, Vector3 planeNormal,
                                                  Vector3 pieceCentre, Vector3 keptCentre, bool hasKept)
        {
            Vector3 n = planeNormal.sqrMagnitude > 1e-12f ? planeNormal.normalized : Vector3.up;

            float d = Vector3.Dot(pieceCentre - planePoint, n);
            if (Mathf.Abs(d) > OnPlaneTolerance) return d >= 0f ? n : -n;

            if (hasKept)
            {
                float k = Vector3.Dot(keptCentre - planePoint, n);
                if (Mathf.Abs(k) > OnPlaneTolerance) return k >= 0f ? -n : n;
            }
            return Vector3.Dot(n, Vector3.up) >= 0f ? n : -n;   // nothing to go on: whichever way is up
        }

        /// <summary>
        /// Direction of the carry: the separation direction bent toward world up.
        ///
        /// ⚠ <b>Only the part of UP that runs ACROSS the cut face is added.</b> Adding world up
        /// whole would, for an offcut leaving DOWNWARD (a posterior cut with the knee flexed), turn
        /// the carry back up through the bone it was just cut from. With the across-face part only,
        /// the carry always moves further from the face, and bends upward wherever that is possible.
        /// </summary>
        public static Vector3 CarryDirection(Vector3 separation, float upwardBias)
        {
            Vector3 sep     = separation.sqrMagnitude > 1e-12f ? separation.normalized : Vector3.up;
            Vector3 upAcross = Vector3.up - sep * Vector3.Dot(Vector3.up, sep);
            Vector3 c       = sep + upAcross * Mathf.Max(0f, upwardBias);
            return c.sqrMagnitude > 1e-8f ? c.normalized : sep;
        }

        /// <summary>The pose <paramref name="t"/> seconds after the cut landed.</summary>
        public static FragmentSeparationPose Evaluate(float t, Vector3 separation, FragmentSeparationProfile p)
        {
            Vector3 sep   = separation.sqrMagnitude > 1e-12f ? separation.normalized : Vector3.up;
            Vector3 carry = CarryDirection(sep, p.UpwardBias);

            float tLift  = t - p.HoldSeconds;
            float tCarry = tLift - p.LiftSeconds;

            float lift  = Mathf.Clamp01(tLift  / Mathf.Max(0.01f, p.LiftSeconds));
            float carryK = Mathf.Clamp01(tCarry / Mathf.Max(0.01f, p.CarrySeconds));

            float liftEased  = 1f - Mathf.Pow(1f - lift, 3f);                     // ease-out cubic
            float carryEased = 0.5f - 0.5f * Mathf.Cos(carryK * Mathf.PI);       // ease-in-out sine

            Vector3 offset = sep * (p.LiftDistance * liftEased) + carry * (p.CarryDistance * carryEased);

            Vector3 axis = Vector3.Cross(sep, Vector3.up);
            if (axis.sqrMagnitude < 1e-6f) axis = Vector3.Cross(sep, Vector3.right);
            Quaternion turn = Quaternion.AngleAxis(p.TumbleDegrees * carryEased, axis.normalized);

            float vanish   = Mathf.Clamp(p.VanishSeconds, 0f, p.CarrySeconds);
            float vanishK  = vanish > 0f ? Mathf.Clamp01((tCarry - (p.CarrySeconds - vanish)) / vanish) : (carryK >= 1f ? 1f : 0f);
            float scale    = 1f - vanishK * vanishK;                              // ease-in quad to zero

            return new FragmentSeparationPose(offset, turn, scale, t >= p.TotalSeconds);
        }
    }

    /// <summary>
    /// Drives ONE resected piece off the bone after a cut: a short slide straight off the cut face,
    /// a carry up and away with a slight turn, then it shrinks out of sight and is destroyed. Added
    /// by <see cref="CutterBase"/> to every piece that is not kept — so every cutter in the project
    /// separates its offcuts the same way, with no scene wiring.
    ///
    /// ⚠ <b>The piece stops being bone the moment it starts moving.</b> Its colliders are switched
    /// off (a saw, a hand or a seating query must never meet an offcut in flight), its Rigidbody is
    /// made kinematic (gravity would fight the motion) and its <see cref="SurgicalMeshTarget"/> is
    /// disabled — a disabled target leaves the cut registry, and is exactly what stops the next
    /// plane's lineage lookup handing a cutter the departing offcut instead of the anchored bone.
    ///
    /// ⚠ <b>Motion is about the VISUAL centre, never the pivot.</b> A cut piece inherits the bone's
    /// transform, whose origin is the armature's — often tens of centimetres from the piece. Turned
    /// or shrunk about the pivot it would swing across the room; here it turns and shrinks in place.
    ///
    /// Undo is unaffected: <c>ResectionHistory</c> destroys a cut's pieces, and destroying a piece
    /// mid-flight simply ends its flight.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("")]   // added by CutterBase at runtime, never authored
    public class FragmentSeparation : MonoBehaviour
    {
        private FragmentSeparationProfile _profile;
        private Vector3    _separation;
        private Vector3    _centre0;
        private Vector3    _pivotFromCentre;
        private Quaternion _rotation0;
        private Vector3    _scale0;
        private float      _elapsed;

        /// <summary>The direction the piece is leaving in, off the cut face (world).</summary>
        public Vector3 SeparationDirection => _separation;

        /// <summary>
        /// Start separating <paramref name="piece"/> from the cut at
        /// (<paramref name="planePoint"/>, <paramref name="planeNormal"/>).
        /// <paramref name="kept"/> is the piece that stays, used only when the offcut lies on the plane.
        /// </summary>
        public static FragmentSeparation Begin(GameObject piece, Vector3 planePoint, Vector3 planeNormal,
                                               GameObject kept, FragmentSeparationProfile profile)
        {
            if (piece == null || profile == null) return null;

            if (!TryVisualCentre(piece, out Vector3 centre))
                centre = piece.transform.position;

            Vector3 keptCentre = Vector3.zero;
            bool hasKept = kept != null && TryVisualCentre(kept, out keptCentre);

            var s = piece.GetComponent<FragmentSeparation>();
            if (s == null) s = piece.AddComponent<FragmentSeparation>();
            s._profile    = profile;
            s._separation = FragmentSeparationPath.SeparationDirection(planePoint, planeNormal, centre, keptCentre, hasKept);
            s._centre0    = centre;
            s._pivotFromCentre = piece.transform.position - centre;
            s._rotation0  = piece.transform.rotation;
            s._scale0     = piece.transform.localScale;
            s._elapsed    = 0f;
            s.Release();

            // One line per offcut, so "did it run?" is answered in the console rather than guessed.
            Debug.Log($"[FragmentSeparation] '{piece.name}' cut free — lifting off the face along " +
                      $"{s._separation:F2}, gone in {profile.TotalSeconds:F2}s.", piece);
            return s;
        }

        // The piece is no longer bone: nothing may collide with it, fall it, or cut it again.
        private void Release()
        {
            foreach (var c in GetComponentsInChildren<Collider>(true)) c.enabled = false;

            foreach (var rb in GetComponentsInChildren<Rigidbody>(true))
            {
                if (!rb.isKinematic)
                {
                    rb.linearVelocity  = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                rb.isKinematic   = true;
                rb.useGravity    = false;
                rb.interpolation = RigidbodyInterpolation.None;   // this component owns the pose
            }

            foreach (var t in GetComponentsInChildren<SurgicalMeshTarget>(true)) t.enabled = false;
        }

        private void LateUpdate()
        {
            _elapsed += Time.deltaTime;
            FragmentSeparationPose pose = FragmentSeparationPath.Evaluate(_elapsed, _separation, _profile);

            Vector3 centre = _centre0 + pose.Offset;
            transform.SetPositionAndRotation(centre + pose.Turn * (_pivotFromCentre * pose.Scale),
                                             pose.Turn * _rotation0);
            transform.localScale = _scale0 * pose.Scale;

            if (pose.Finished) Destroy(gameObject);
        }

        /// <summary>Centre of everything the piece draws, read ONCE (a world AABB shifts as it turns).</summary>
        private static bool TryVisualCentre(GameObject go, out Vector3 centre)
        {
            centre = default;
            var renderers = go.GetComponentsInChildren<Renderer>();
            bool any = false;
            Bounds b = default;
            foreach (var r in renderers)
            {
                if (r == null || !r.enabled) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            if (any) centre = b.center;
            return any;
        }
    }
}
