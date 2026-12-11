using System.Collections.Generic;
using UnityEngine;

namespace MeshCutSystem
{
    public delegate void OnCutDelegate(bool success, CutInfo info);
    public delegate void OnCreatedDelegate(CutInfo info, CutCreationData cData);

    public class CutInfo
    {
        public SurgicalMeshTarget Target;
        /// <summary>Target's name captured on the main thread, so the async worker can log safely
        /// without calling Unity's main-thread-only Object.name.</summary>
        public string             TargetName;
        public CutPlane           Plane;

        /// <summary>Which side THIS cut keeps as the primary, overriding the target's global
        /// <c>PrimarySelection</c> rule. Set by the cutter that fired the cut (see
        /// <see cref="CutterBase.PrimaryKeepSide"/>); defaults to deferring to the target.</summary>
        public CutKeepSide        KeepSide = CutKeepSide.UseTargetRule;

        /// <summary>
        /// SEGMENT rather than RESECT: keep EVERY output piece skinned and anchored to the
        /// armature instead of only the primary, so the cut divides the mesh without any
        /// part detaching, falling or being cleaned up.
        ///
        /// A normal cut answers "which half do I keep?" — one side stays bound to the rig and
        /// the other becomes a loose Rigidbody. That is right for a resection, but it cannot
        /// express a POCKET: the PS box needs three planes to isolate one enclosed block, and
        /// the first two of those would each sever a condyle and drop it on the floor.
        ///
        /// With this set, all pieces stay put and stay cuttable, so the planes can be applied
        /// one after another and only the finally-enclosed block is removed. Off by default —
        /// every existing cutter (the 4-in-1 block, the tibial and tool cutters) is unaffected.
        /// </summary>
        public bool               SegmentInPlace = false;

        /// <summary>
        /// Optional convex volume, IN TARGET-LOCAL SPACE, that the output islands are classified
        /// against — see <see cref="CutRegion"/> for why. Set by <see cref="CutterBase.Cut"/> from
        /// <see cref="CutterBase.TryBuildCutRegion"/>; <see cref="HasRegion"/> stays false for every
        /// cutter that does not opt in, and those take an identical code path to before.
        /// </summary>
        public CutRegion          Region;

        /// <summary>True when <see cref="Region"/> is set and the islands were classified.</summary>
        public bool               HasRegion;

        public Mesh               OriginalMesh;
        public CutVirtualMesh     VirtualMesh;
        public Matrix4x4[]        Bindposes;

        public CutVirtualMesh[] CreatedMeshes;
        public int[]            Sides;
        public int[]            BT;

        /// <summary>Per-island verdict against <see cref="Region"/>, sized and ordered parallel to
        /// <see cref="Sides"/> / <see cref="BT"/>. Null when <see cref="HasRegion"/> is false.</summary>
        public RegionFit[]      RegionFits;

        /// <summary>Per-island COUNT of vertices inside <see cref="Region"/>, parallel to
        /// <see cref="RegionFits"/>. This is the measure to RANK pieces by — see
        /// <see cref="CutRegion.Classify"/> for why the fraction below must not be.</summary>
        public int[]            RegionInsideCount;

        /// <summary>Per-island share of vertices that fell inside <see cref="Region"/> (0-1),
        /// parallel to <see cref="RegionFits"/>. Diagnostic ONLY: a region converted into the wrong
        /// space reads 0 on every island, which is otherwise indistinguishable from a cut that
        /// simply missed. Do not rank on it — it favours small pieces.</summary>
        public float[]          RegionInside;

        public List<Vector3>    LocalFaceCenters = new List<Vector3>();

        public OnCutDelegate     OnCut;
        public OnCreatedDelegate OnCreated;

        public CutInfo(SurgicalMeshTarget target, CutPlane plane, OnCutDelegate onCut, OnCreatedDelegate onCreated)
        {
            Target     = target;
            TargetName = target != null ? target.name : "null";   // read on main thread; worker logs this
            Plane      = plane;
            OnCut      = onCut;
            OnCreated  = onCreated;

            CutMeshBuilder.GetMeshInfo(target, out OriginalMesh, out Bindposes, out bool temporary);
            VirtualMesh = new CutVirtualMesh(OriginalMesh);

            // The virtual mesh has COPIED every array it needs, so a pose bake made for this cut
            // has done its job. Left alive, each cut kept a full copy of the bone for the session.
            // (This runs on the main thread: the cutter builds the info before queueing the work.)
            if (temporary && OriginalMesh != null)
            {
                if (Application.isPlaying) Object.Destroy(OriginalMesh);
                else                       Object.DestroyImmediate(OriginalMesh);
                OriginalMesh = null;
            }
        }

        public List<Vector3> GetWorldFaceCenters()
        {
            var result = new List<Vector3>();
            foreach (var c in LocalFaceCenters)
                result.Add(Target.transform.TransformPoint(c));
            return result;
        }
    }
}
