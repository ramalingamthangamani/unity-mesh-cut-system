using UnityEngine;

namespace MeshCutSystem
{
    /// <summary>
    /// How one cut piece sits relative to a <see cref="CutRegion"/>.
    ///
    /// The three verdicts answer three different questions the PS box sequence asks, in order:
    /// which piece may be discarded (<see cref="Outside"/>), which piece still HOLDS the box and
    /// must be carried into the next wall cut (<see cref="Straddles"/>), and which piece IS the
    /// box, fully freed by the last wall (<see cref="Inside"/>).
    /// </summary>
    public enum RegionFit
    {
        /// <summary>No part of the piece falls in the region.</summary>
        Outside = 0,

        /// <summary>The piece crosses the region boundary — part in, part out. Mid-sequence this
        /// is the piece the remaining walls still have to cut.</summary>
        Straddles = 1,

        /// <summary>The whole piece lies within the region: an isolated block.</summary>
        Inside = 2,
    }

    /// <summary>What "this piece is in the region" is taken to mean.</summary>
    public enum RegionContainment
    {
        /// <summary>Only the piece's centroid is tested. Cheap, and never reports
        /// <see cref="RegionFit.Straddles"/> — a piece is simply in or out.</summary>
        Centroid,

        /// <summary>Every vertex is tested. For a CONVEX region this is exact: a convex volume
        /// containing all of a mesh's vertices contains the mesh. This is the "strictly inside"
        /// reading and the default.</summary>
        AllVertices,
    }

    /// <summary>
    /// One bounding plane of a <see cref="CutRegion"/>: a point on it and the INWARD normal, so
    /// <see cref="SignedDistance"/> is positive inside the region.
    ///
    /// Deliberately its own type rather than a reference to <c>VRKneeSurgery.PSBox.PSBoxCavity.BoxPlane</c>:
    /// the cutting fork must not depend on the game layer. Callers convert their own plane type
    /// into this one at the seam (see <see cref="CutterBase.TryBuildCutRegion"/>).
    /// </summary>
    public readonly struct CutRegionPlane
    {
        public readonly Vector3 Point;

        /// <summary>Unit normal pointing INTO the region.</summary>
        public readonly Vector3 Normal;

        public CutRegionPlane(Vector3 point, Vector3 normal)
        {
            Point  = point;
            Normal = normal;
        }

        /// <summary>Distance from the plane along its inward normal — positive inside the region.</summary>
        public float SignedDistance(Vector3 point) => Vector3.Dot(point - Point, Normal);

        /// <summary>True when the plane has a usable normal (a missing source yields zero).</summary>
        public bool IsValid => Normal.sqrMagnitude > 0.5f;
    }

    /// <summary>
    /// A convex volume, expressed as the intersection of inward-facing half-spaces, that a cut can
    /// be classified against.
    ///
    /// WHY THIS EXISTS. A plane cut is an infinite half-space, so a cutter that chains several
    /// planes to isolate a pocket — the PS box's back wall plus two side walls — has no way to say
    /// which of the surviving fragments is the pocket. The old answer was a probe point plus a
    /// maximum bounding-box diagonal: a heuristic that reads "the whole medial condyle" as the box
    /// whenever the earlier resections that would have closed the volume have not been made. This
    /// replaces both with an explicit volumetric test.
    ///
    /// This does NOT bound the cut itself. The planes still slice the whole mesh; the region only
    /// classifies the pieces that come out. Constraining triangle classification inside
    /// <see cref="MeshCutter.Cut"/> — so out-of-region triangles are never split, and the resulting
    /// boundary is capped on each face of the volume — is a much larger change and is deliberately
    /// not attempted here.
    ///
    /// THREAD SAFETY. Instances are evaluated on the cut worker thread, so every member is pure
    /// math over <see cref="Vector3"/> / <see cref="Bounds"/> — no Unity API calls, no Object
    /// access. A worker touching a Unity API silently aborts the resection with a GetName
    /// exception (see CLAUDE.md §7). Keep it that way: build the region on the main thread, hand
    /// the struct over, and never reach back through it.
    ///
    /// SPACE. A region is authored in WORLD space and converted to the target's LOCAL space by
    /// <see cref="ToSpace"/> before the worker sees it, because <c>CutVirtualMesh.Vertices</c> are
    /// target-local. The conversion must use the same matrix <see cref="CutterBase.Cut"/> builds
    /// for the cut plane, lossy-scale compensation included — these leg bones run at ~100x, and a
    /// region converted without it lands metres from the mesh, where every test silently answers
    /// <see cref="RegionFit.Outside"/> and the fallback fires with no error at all.
    /// </summary>
    public readonly struct CutRegion
    {
        /// <summary>The bounding half-spaces, all normals pointing INWARD.</summary>
        public readonly CutRegionPlane[] Planes;

        /// <summary>
        /// Slack on every boundary test, in the units of the space the region is expressed in.
        ///
        /// Non-negotiable, not a nicety: a fragment cut ALONG one of these walls has its whole cap
        /// face lying exactly on that plane, so an exact <c>SignedDistance &gt;= 0</c> test flickers
        /// negative on float error and the block reads as straddling its own boundary.
        /// </summary>
        public readonly float Tolerance;

        /// <summary>An extra axis-aligned constraint, ANDed with the half-spaces. Optional because
        /// a half-space set need not be closed — the PS box's distal opening is deliberately left
        /// unbounded — and a caller that can supply a real extent (a swept volume, say) gets a
        /// closed test for free.</summary>
        public readonly bool Bounded;

        /// <summary>Only meaningful when <see cref="Bounded"/> is true.</summary>
        public readonly Bounds Bounds;

        /// <summary>What counts as containment for a whole piece.</summary>
        public readonly RegionContainment Containment;

        public CutRegion(CutRegionPlane[] planes, float tolerance,
                         RegionContainment containment = RegionContainment.AllVertices)
        {
            Planes      = planes;
            Tolerance   = Mathf.Max(0f, tolerance);
            Containment = containment;
            Bounded     = false;
            Bounds      = default;
        }

        public CutRegion(CutRegionPlane[] planes, float tolerance, RegionContainment containment,
                         Bounds bounds)
        {
            Planes      = planes;
            Tolerance   = Mathf.Max(0f, tolerance);
            Containment = containment;
            Bounded     = true;
            Bounds      = bounds;
        }

        /// <summary>True when there is at least one usable plane to test against.</summary>
        public bool IsValid
        {
            get
            {
                if (Planes == null || Planes.Length == 0) return false;
                for (int i = 0; i < Planes.Length; i++)
                    if (!Planes[i].IsValid) return false;
                return true;
            }
        }

        /// <summary>Is this point inside every half-space (and the optional bounds), within
        /// <see cref="Tolerance"/>?</summary>
        public bool Contains(Vector3 point)
        {
            if (Planes == null) return false;

            for (int i = 0; i < Planes.Length; i++)
                if (Planes[i].SignedDistance(point) < -Tolerance) return false;

            if (!Bounded) return true;

            Vector3 min = Bounds.min;
            Vector3 max = Bounds.max;
            return point.x >= min.x - Tolerance && point.x <= max.x + Tolerance
                && point.y >= min.y - Tolerance && point.y <= max.y + Tolerance
                && point.z >= min.z - Tolerance && point.z <= max.z + Tolerance;
        }

        /// <summary>
        /// Classify one cut island. <paramref name="insideCount"/> is how many of its vertices fell
        /// in the region.
        ///
        /// The COUNT, not the fraction, is what ranks two straddling pieces against each other. A
        /// fraction is biased towards small pieces — a 3 cm fragment reading 23% holds far less of
        /// the region than a 13 cm bone reading 17% — and ranking on it carried a fragment forward
        /// that the next wall's plane then missed entirely. The fraction is still worth having, but
        /// as a DIAGNOSTIC: a correct region reads ~0 or ~1 on nearly every piece, while one that
        /// landed in the wrong space reads 0 on all of them.
        /// </summary>
        public RegionFit Classify(Vector3[] vertices, out int insideCount)
        {
            insideCount = 0;
            if (!IsValid || vertices == null || vertices.Length == 0) return RegionFit.Outside;

            if (Containment == RegionContainment.Centroid)
            {
                Vector3 sum = Vector3.zero;
                for (int i = 0; i < vertices.Length; i++) sum += vertices[i];

                bool hit = Contains(sum / vertices.Length);
                insideCount = hit ? vertices.Length : 0;
                return hit ? RegionFit.Inside : RegionFit.Outside;
            }

            for (int i = 0; i < vertices.Length; i++)
                if (Contains(vertices[i])) insideCount++;

            if (insideCount == 0)               return RegionFit.Outside;
            if (insideCount == vertices.Length) return RegionFit.Inside;
            return RegionFit.Straddles;
        }

        /// <summary>
        /// Re-express this region in another space. Points go through <paramref name="m"/>; normals
        /// go through its inverse-transpose so a non-uniform scale cannot shear them off the
        /// surface they bound; the tolerance is scaled by the matrix's mean length factor so a
        /// tolerance authored in metres stays the same physical slack after the ~100x bone scale.
        /// An optional <see cref="Bounds"/> is carried over as the AABB of its eight transformed
        /// corners — a superset under rotation, which can only ever be permissive.
        /// </summary>
        public CutRegion ToSpace(Matrix4x4 m)
        {
            if (!IsValid) return default;

            Matrix4x4 normalMatrix = m.inverse.transpose;
            var planes = new CutRegionPlane[Planes.Length];
            for (int i = 0; i < Planes.Length; i++)
                planes[i] = new CutRegionPlane(
                    m.MultiplyPoint3x4(Planes[i].Point),
                    normalMatrix.MultiplyVector(Planes[i].Normal).normalized);

            float tolerance = Tolerance * LengthScale(m);

            if (!Bounded) return new CutRegion(planes, tolerance, Containment);

            Vector3 c = Bounds.center;
            Vector3 e = Bounds.extents;
            Bounds  b = new Bounds(m.MultiplyPoint3x4(c + new Vector3(-e.x, -e.y, -e.z)), Vector3.zero);
            for (int i = 1; i < 8; i++)
            {
                Vector3 corner = new Vector3(
                    (i & 1) == 0 ? -e.x : e.x,
                    (i & 2) == 0 ? -e.y : e.y,
                    (i & 4) == 0 ? -e.z : e.z);
                b.Encapsulate(m.MultiplyPoint3x4(c + corner));
            }

            return new CutRegion(planes, tolerance, Containment, b);
        }

        /// <summary>Mean factor by which <paramref name="m"/> scales a length. Averaged over the
        /// three basis vectors so a slightly non-uniform scale gives a sensible middle value
        /// rather than whichever axis happened to be asked for.</summary>
        public static float LengthScale(Matrix4x4 m)
        {
            float x = m.MultiplyVector(Vector3.right).magnitude;
            float y = m.MultiplyVector(Vector3.up).magnitude;
            float z = m.MultiplyVector(Vector3.forward).magnitude;
            return (x + y + z) / 3f;
        }
    }
}
