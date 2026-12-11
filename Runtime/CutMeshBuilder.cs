using System;
using UnityEngine;

namespace MeshCutSystem
{
    public class CutCreationData
    {
        public GameObject[]         CreatedObjects;
        public SurgicalMeshTarget[] CreatedTargets;

        /// <summary>Index into <see cref="CreatedObjects"/> of the kept PRIMARY piece — the one
        /// that stays anchored to the armature. Everything else is a resected fragment. -1 when
        /// no piece qualified. Lets callers act on "the fragments" without re-deriving which is
        /// which from renderer types.</summary>
        public int                  PrimaryIndex = -1;

        public CutCreationData(int size)
        {
            CreatedObjects = new GameObject[size];
            CreatedTargets = new SurgicalMeshTarget[size];
        }
    }

    public static class CutMeshBuilder
    {
        /// <summary>
        /// Raised once per built piece, as <c>(source, piece, isPrimary)</c>.
        ///
        /// A cut does not modify a bone — it destroys it and builds new GameObjects carrying only
        /// a renderer, a collider and a <see cref="SurgicalMeshTarget"/>. Everything else authored
        /// on that bone dies with the original. This is the seam that lets systems OUTSIDE the
        /// cutting fork put their own components back, without the fork having to know what any of
        /// them are (see <c>VRKneeSurgery.Cutting.CutPieceInheritance</c>).
        ///
        /// Fired from here rather than from the cutter because this is the only place that knows
        /// both the bone a piece came from and whether it is the kept half. Fires for EVERY piece;
        /// subscribers decide which ones they care about.
        /// </summary>
        public static event Action<SurgicalMeshTarget, SurgicalMeshTarget, bool> PieceCreated;

        public static CutCreationData CreateObjects(CutInfo info, Material defaultMaterial, int vertexThreshold)
        {
            if (info.Target == null) return null;

            CutVirtualMesh[]  vMeshes = info.CreatedMeshes;
            CutCreationData   cData   = new CutCreationData(vMeshes.Length);
            SurgicalMeshTarget target = info.Target;

            Material[] mats    = GetMaterials(target.gameObject);
            Material[] matsNew = new Material[mats.Length + 1];
            mats.CopyTo(matsNew, 0);
            matsNew[matsNew.Length - 1] = target.FaceMaterial != null ? target.FaceMaterial : defaultMaterial;
            mats = matsNew;

            // ── Anchor-based primary selection ───────────────────────────────
            // "Primary" (the kept, anchored half) is the piece whose centroid is
            // CLOSEST to the rig root bone — independent of which plane side it
            // landed on. This makes the keeper deterministic regardless of blade
            // approach direction. We resolve the winning piece index first, then
            // force its KeepSkinned flag on (and the others off) while building.
            int primaryIndex = ResolvePrimaryIndex(info, target, vMeshes, vertexThreshold);
            cData.PrimaryIndex = primaryIndex;

            for (int i = 0; i < vMeshes.Length; i++)
            {
                if (vMeshes[i].Vertices.Length < vertexThreshold) continue;

                int            bt    = info.BT[i];
                CutVirtualMesh vMesh = vMeshes[i];

                // Force this piece's keep flag from the anchor decision: the piece
                // closest to the root bone is the kept primary; every other piece
                // is a resected part that detaches and falls. We write it onto the
                // source target's KeepSkinned[bt] so CreateMesh (which reads
                // target.KeepSkinned[bt]) and the propagation below both agree.
                // Segmenting keeps EVERY piece skinned, not just the primary: a PS box prep
                // divides the femur with three planes, and the pieces the first two separate
                // (the condyles) are retained bone that must go on deforming with the rig.
                // The bone weights for both sides are already solved on the worker
                // (vMesh.BoneWeights), so this costs nothing beyond the extra rebind.
                // A region cut says the same thing far more directly: everything the region did NOT
                // enclose is retained bone and stays anchored, and only the enclosed block is a
                // candidate to come out. Without this the pieces a mid-sequence wall frees — a
                // condyle, say — would be judged by the anchor heuristic alone and one of them
                // would detach and fall.
                bool isPrimary = (i == primaryIndex);
                bool retainedByRegion = info.HasRegion && !IsRegionBlock(info, i);
                target.KeepSkinned[bt] = isPrimary || info.SegmentInPlace || retainedByRegion;

                Mesh mesh = new Mesh();
                mesh.vertices     = vMesh.Vertices;
                mesh.triangles    = vMesh.Triangles;
                mesh.normals      = vMesh.Normals;
                mesh.uv           = vMesh.UVs;
                mesh.subMeshCount = vMesh.SubMeshCount;
                for (int j = 0; j < vMesh.SubMeshCount; j++)
                    mesh.SetIndices(vMesh.GetIndices(j), MeshTopology.Triangles, j);

                GameObject root   = null;
                Transform  parent = null;
                CreateMesh(ref root, ref parent, target, mesh, vMesh, mats, bt, target.InitialScale, info);

                parent.name = $"({i}/{vMeshes.Length})" + parent.name.Replace("(Clone)", "");

                var nTarget = root.GetComponent<SurgicalMeshTarget>();
                if (nTarget == null) nTarget = root.AddComponent<SurgicalMeshTarget>();

                nTarget.GameobjectRoot       = parent.gameObject;
                nTarget.OverrideFaceMaterial = target.OverrideFaceMaterial;
                nTarget.SeparateMeshes       = target.SeparateMeshes;
                nTarget.LargestClusterOnly   = target.LargestClusterOnly;
                nTarget.KeepClusterCount     = target.KeepClusterCount;
                nTarget.ApplyTranslation     = target.ApplyTranslation;
                // Carry the primary-selection rule to the kept piece so a redo / re-cut of
                // THIS bone anchors the same half (e.g. the femur stays FarthestFromRoot instead
                // of silently reverting to Auto and dropping the wrong side on the second cut).
                nTarget.PrimarySelection     = target.PrimarySelection;
                // Same reason: a second cut of a surface-mesh bone must not fall back to a capsule.
                nTarget.KeptPieceCollider    = target.KeptPieceCollider;
                // Preserve the per-side keep/fall config so re-cutting THIS piece
                // again yields one kept side + one falling side. The anchor rule
                // re-decides primary on every cut, so we only need a sane default
                // here: side 0 kept, side 1 falls.
                nTarget.KeepSkinned[0]       = true;
                nTarget.KeepSkinned[1]       = false;
                // Calibrate to the original authored scale so size never drifts across cuts.
                nTarget.InheritInitialScale(target.InitialScale);

                // ⚠ A LOOSE PIECE OF A SKINNED BONE MUST BE DRAWN AT WORLD SCALE 1. Its vertices come
                // from SkinnedMeshRenderer.BakeMesh(mesh) — the one-argument form, which bakes the
                // posed bone in the renderer's frame WITHOUT its scale. The kept piece is unaffected
                // (it is skinned again, and its bindposes take the scale back out), but an UNSKINNED
                // piece is drawn by its own transform, and the line above has just given it the
                // armature's ~100× scale: the offcut was drawn a hundred times too big, metres from
                // the leg, so no trainee ever saw a cut piece come away.
                if (target.IsSkinned && root.GetComponent<SkinnedMeshRenderer>() == null)
                    root.transform.localScale = UnitWorldScaleUnder(root.transform.parent);

                if (target.Inherit[bt])
                {
                    for (int j = 0; j < 2; j++)
                    {
                        nTarget.DefaultBehaviour[j]   = target.DefaultBehaviour[j];
                        nTarget.CreateRigidbody[j]    = target.CreateRigidbody[j];
                        nTarget.IsKinematic[j]        = target.IsKinematic[j];
                        nTarget.UseGravity[j]         = target.UseGravity[j];
                        nTarget.CreateMeshCollider[j] = target.CreateMeshCollider[j];
                        nTarget.Inherit[j]            = target.Inherit[j];
                    }
                }
                else
                {
                    for (int j = 0; j < 2; j++)
                    {
                        nTarget.DefaultBehaviour[j]   = target.DefaultBehaviour[bt];
                        nTarget.CreateRigidbody[j]    = target.CreateRigidbody[bt];
                        nTarget.IsKinematic[j]        = target.IsKinematic[bt];
                        nTarget.UseGravity[j]         = target.UseGravity[bt];
                        nTarget.CreateMeshCollider[j] = target.CreateMeshCollider[bt];
                        nTarget.Inherit[j]            = false;
                    }
                }

                cData.CreatedObjects[i] = parent.gameObject;
                cData.CreatedTargets[i] = nTarget;

                // Last, so subscribers see a fully configured piece rather than a half-built one.
                PieceCreated?.Invoke(target, nTarget, isPrimary);
            }

            return cData;
        }

        /// <summary>
        /// Picks which output piece is the kept "primary" (stays skinned, never falls).
        /// The anchor heuristic compares each piece's centroid against the rig ROOT BONE's
        /// world position: <see cref="SurgicalMeshTarget.PrimaryPick.Auto"/> keeps the
        /// CLOSEST piece (correct for the tibia); <see cref="SurgicalMeshTarget.PrimaryPick.FarthestFromRoot"/>
        /// keeps the FARTHEST — its exact inverse, for the femur, which shares the leg rig's
        /// root bone (ThighBone) but whose retained proximal shaft is the far half. Pieces are
        /// reconstructed in the target's local space, so we transform their local centroid by
        /// the target's localToWorld before comparing. Falls back to index 0 when no root bone
        /// is available (e.g. non-skinned targets), preserving prior behaviour.
        /// </summary>
        static int ResolvePrimaryIndex(CutInfo info, SurgicalMeshTarget target, CutVirtualMesh[] vMeshes, int vertexThreshold)
        {
            // A region verdict outranks every rule below it, because it is the only one that
            // answers the question directly. The primary is the RETAINED bone, so a piece the
            // region fully encloses — the isolated block — is never eligible for it, whatever the
            // keep-side or the anchor distance would otherwise say. Region-less cuts skip all of
            // this: IsRegionBlock is false for every index and the fallback is plain 0 as before.
            int fallback = FirstNonBlock(info, vMeshes.Length);

            // Per-CUT keep-side wins over everything else: it is the only remaining rule that can give different
            // answers for different planes resecting the SAME bone (the 4-in-1 femoral block, where
            // each plane keeps the half facing the femur's core). Judged against this cut's own
            // plane normal via info.Sides — NOT info.BT, which is remapped through world Y and so
            // flips if the leg is flexed between cuts.
            if (info.KeepSide != CutKeepSide.UseTargetRule && info.Sides != null)
            {
                int wantSide = info.KeepSide == CutKeepSide.AbovePlane ? 0 : 1;

                // Largest qualifying piece on that side. LargestClusterOnly + KeepClusterCount = 2
                // means a side can yield two islands; the retained bone is always the bigger one,
                // and the smaller is debris that should fall.
                int bestOnSide  = -1;
                int bestVerts   = -1;
                for (int i = 0; i < vMeshes.Length && i < info.Sides.Length; i++)
                {
                    var verts = vMeshes[i].Vertices;
                    if (verts == null || verts.Length == 0 || verts.Length < vertexThreshold) continue;
                    if (IsRegionBlock(info, i)) continue;
                    if (info.Sides[i] != wantSide) continue;
                    if (verts.Length <= bestVerts) continue;
                    bestVerts  = verts.Length;
                    bestOnSide = i;
                }

                // Nothing on the requested side (plane missed, or that half fell below the vertex
                // threshold) — fall through to the target's rule rather than keeping nothing.
                if (bestOnSide >= 0) return bestOnSide;
            }

            // Explicit per-index override wins over the anchor heuristic. Fragile — the piece
            // index couples to which side of the plane a piece landed on (i.e. the plane normal
            // direction), so prefer Auto / FarthestFromRoot. Kept for authored edge cases; only
            // honoured when it names a real (above-threshold) piece.
            int forced = target.PrimarySelection switch
            {
                SurgicalMeshTarget.PrimaryPick.KeepIndex0 => 0,
                SurgicalMeshTarget.PrimaryPick.KeepIndex1 => 1,
                _                                         => -1,
            };
            if (forced >= 0 && forced < vMeshes.Length
                && !IsRegionBlock(info, forced)
                && vMeshes[forced].Vertices != null
                && vMeshes[forced].Vertices.Length >= vertexThreshold)
                return forced;

            // Anchor-distance heuristic. FarthestFromRoot flips the comparison so the piece
            // whose centroid is FARTHEST from the root bone wins; every other mode (Auto) keeps
            // the CLOSEST. Purely geometric — independent of plane side ordering / normal sign.
            bool farthest = target.PrimarySelection == SurgicalMeshTarget.PrimaryPick.FarthestFromRoot;

            var skinned = target.SkinnedMeshRenderer;
            Transform anchor = skinned != null ? skinned.rootBone : null;
            if (anchor == null) return fallback;   // no anchor → keep direction-based side 0

            Vector3   anchorWorld = anchor.position;
            Matrix4x4 l2w         = target.transform.localToWorldMatrix;

            int   best    = -1;
            float bestVal = farthest ? float.MinValue : float.MaxValue;
            for (int i = 0; i < vMeshes.Length; i++)
            {
                var verts = vMeshes[i].Vertices;
                if (verts == null || verts.Length < vertexThreshold || verts.Length == 0) continue;
                if (IsRegionBlock(info, i)) continue;

                // Local-space centroid of this piece, then to world.
                Vector3 sum = Vector3.zero;
                for (int v = 0; v < verts.Length; v++) sum += verts[v];
                Vector3 centroidLocal = sum / verts.Length;
                Vector3 centroidWorld = l2w.MultiplyPoint3x4(centroidLocal);

                float d = (centroidWorld - anchorWorld).sqrMagnitude;
                if (farthest ? d > bestVal : d < bestVal) { bestVal = d; best = i; }
            }

            return best >= 0 ? best : fallback;
        }

        /// <summary>Is this island the piece the cut's region fully enclosed — i.e. the block the
        /// cutter set out to isolate? False for every index of a region-less cut, which is what
        /// keeps the existing cutters on their original code path.</summary>
        static bool IsRegionBlock(CutInfo info, int index)
            => info.HasRegion
            && info.RegionFits != null
            && index >= 0 && index < info.RegionFits.Length
            && info.RegionFits[index] == RegionFit.Inside;

        /// <summary>Lowest island index that is NOT the region's block, so the "nothing qualified"
        /// fallbacks below cannot land on the one piece that is supposed to come out. Plain 0 for a
        /// region-less cut.</summary>
        static int FirstNonBlock(CutInfo info, int count)
        {
            for (int i = 0; i < count; i++)
                if (!IsRegionBlock(info, i)) return i;
            return 0;
        }

        /// <summary>The local scale that makes a child of <paramref name="parent"/> world scale 1.</summary>
        static Vector3 UnitWorldScaleUnder(Transform parent)
        {
            if (parent == null) return Vector3.one;
            Vector3 p = parent.lossyScale;
            return new Vector3(Mathf.Abs(p.x) > 1e-6f ? 1f / p.x : 1f,
                               Mathf.Abs(p.y) > 1e-6f ? 1f / p.y : 1f,
                               Mathf.Abs(p.z) > 1e-6f ? 1f / p.z : 1f);
        }

        static void CreateMesh(ref GameObject root, ref Transform parent, SurgicalMeshTarget target, Mesh mesh, CutVirtualMesh vMesh, Material[] materials, int bt, Vector3 pieceScale, CutInfo info)
        {
            // Single flattened object per piece. Parented under the SAME parent as the
            // original (e.g. Knee_Final_01) and given the same local transform, so pieces
            // stay inside the rig hierarchy instead of popping out to the scene root.
            var rootObj = target.GameobjectRoot != null ? target.GameobjectRoot : target.gameObject;
            var piece = new GameObject(rootObj.name);
            piece.tag   = rootObj.tag;
            piece.layer = rootObj.layer;

            piece.transform.SetParent(target.transform.parent, false);
            piece.transform.localPosition = target.transform.localPosition;
            piece.transform.localRotation = target.transform.localRotation;
            piece.transform.localScale    = pieceScale;

            var srcSkinned  = target.SkinnedMeshRenderer;
            bool makeSkinned = srcSkinned != null
                            && target.KeepSkinned[bt]                 // this side is the kept/primary part
                            && info.Bindposes != null && info.Bindposes.Length > 0
                            && vMesh.BoneWeights != null && vMesh.BoneWeights.Length == mesh.vertexCount;

            if (makeSkinned)
            {
                // Rebind the cut mesh to the SAME armature the original used, so the piece
                // keeps deforming with the bones. (SkinnedMeshRenderer is driven by the
                // bone matrices, not by its own transform, so it follows the live rig.)
                mesh.boneWeights = vMesh.BoneWeights;
                mesh.bindposes   = info.Bindposes;
                mesh.RecalculateBounds();

                var nRenderer = piece.AddComponent<SkinnedMeshRenderer>();
                nRenderer.sharedMesh          = mesh;
                nRenderer.sharedMaterials     = materials;
                nRenderer.bones               = srcSkinned.bones;     // shared armature transforms
                nRenderer.rootBone            = srcSkinned.rootBone;
                nRenderer.quality             = srcSkinned.quality;
                // ⚠ CULLABLE, LIKE THE BONE IT CAME FROM (2026-10-30). The piece shares the source's
                // root bone, so the source's root-relative bounds ride the limb AND enclose every
                // piece cut from it. `updateWhenOffscreen = true` made every kept piece re-skin its
                // bounds on the CPU each frame and never be frustum-culled — four triangle-soup
                // pieces drawn twice whatever the wearer looked at.
                nRenderer.localBounds         = srcSkinned.localBounds;
                nRenderer.updateWhenOffscreen = srcSkinned.updateWhenOffscreen;

                // Skinned pieces follow the armature (no Rigidbody), so their collider is re-fitted
                // to the live pose by SkinnedColliderUpdater. (Deliberately NOT gated on
                // CreateMeshCollider — a skinned primary must be detectable or it can never be
                // cut again.) WHICH collider is the target's call — see KeptPieceCollider.
                if (vMesh.Vertices.Length > 20)
                    AddSkinnedPieceCollider(piece, target);
            }
            else
            {
                var filter   = piece.AddComponent<MeshFilter>();
                var renderer = piece.AddComponent<MeshRenderer>();
                filter.sharedMesh        = mesh;
                renderer.sharedMaterials = materials;

                // Anchor fallback: this piece was CHOSEN as primary (KeepSkinned[bt]
                // true) but the skinned rebind couldn't be built (missing bindposes/
                // boneweights). Without this guard it would drop into the gravity
                // rigidbody branch below and FALL. Instead, pin it: kinematic, no
                // gravity — the primary never falls even when re-skinning fails.
                bool primaryButNotSkinned = target.KeepSkinned[bt];
                if (primaryButNotSkinned)
                {
                    var rb = piece.AddComponent<Rigidbody>();
                    rb.isKinematic = true;
                    rb.useGravity  = false;
                }
                else if (target.CreateRigidbody[bt])
                {
                    var rb = piece.AddComponent<Rigidbody>();
                    rb.interpolation          = RigidbodyInterpolation.Interpolate;
                    rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
                    rb.isKinematic            = target.IsKinematic[bt];
                    rb.useGravity             = target.UseGravity[bt];
                }

                if (target.CreateMeshCollider[bt] && vMesh.Vertices.Length > 20)
                {
                    var col      = piece.AddComponent<MeshCollider>();
                    col.sharedMesh = mesh;
                    col.convex   = true;
                }
            }

            // The piece owns the mesh it was built from: nothing else does, and a mesh made in
            // code outlives the object drawing it unless somebody destroys it.
            piece.AddComponent<CutPieceMesh>().Own(mesh);

            // Both refs point at the same flattened object so the caller's logic
            // (naming, GameobjectRoot, CreatedObjects) keeps working unchanged.
            root   = piece;
            parent = piece.transform;
        }

        /// <summary>
        /// The kept skinned piece's collider, as the target asks.
        ///
        /// ⚠ <b>A FITTED CAPSULE IS NOT THE BONE.</b> It was the only choice until 2026-09-15, and
        /// its radius is the bone's widest cross-section: on the resected tibia every contact, pin
        /// and seat query after the cut registered on a pill tens of millimetres proud of the
        /// drawn shaft, while the intact bone before it used the exact posed mesh. A surface-mesh
        /// target keeps that exact collider across the resection.
        ///
        /// ⚠ <b>ORDER IS LOAD-BEARING.</b> <see cref="SkinnedColliderUpdater"/> caches its collider
        /// in <c>Awake</c>, which runs inside <c>AddComponent</c> — so the collider must exist
        /// first. And that first bake can land before the new renderer has been skinned once,
        /// while the updater only re-bakes on a POSE change: a leg lying still would keep the
        /// empty first bake for good. <see cref="SkinnedColliderUpdater.MarkDirty"/> forces one
        /// honest re-bake on the next LateUpdate.
        ///
        /// The updater bakes WITH scale into a collider on this same transform; that pairing is
        /// measured correct (Tools ▸ VR Knee Surgery ▸ Knee ▸ Report Bone Collider Fit) — baking
        /// without scale is the one that lands 100× oversized.
        /// </summary>
        static void AddSkinnedPieceCollider(GameObject piece, SurgicalMeshTarget target)
        {
            var srcUpdater = target.GetComponent<SkinnedColliderUpdater>();

            if (target.KeptPieceCollider == SurgicalMeshTarget.PieceCollider.SurfaceMesh)
            {
                bool convex = srcUpdater != null && srcUpdater.bakeConvex;
                var col = piece.AddComponent<MeshCollider>();
                col.convex = convex;

                var updater = piece.AddComponent<SkinnedColliderUpdater>();
                updater.bakeConvex = convex;
                CopyBakeCadence(srcUpdater, updater);
                updater.MarkDirty();
                return;
            }

            var capsule    = piece.AddComponent<CapsuleCollider>();
            var srcCapsule = target.GetComponent<CapsuleCollider>();
            if (srcCapsule != null) capsule.direction = srcCapsule.direction;  // keep the authored long axis
            CopyBakeCadence(srcUpdater, piece.AddComponent<SkinnedColliderUpdater>());
        }

        /// <summary>The authored bake cadence travels with the bone — both paths, not just the mesh one.</summary>
        static void CopyBakeCadence(SkinnedColliderUpdater source, SkinnedColliderUpdater piece)
        {
            if (source == null) return;
            piece.bakeEveryNFrames           = source.bakeEveryNFrames;
            piece.androidMinBakeEveryNFrames = source.androidMinBakeEveryNFrames;
        }

        public static void TranslateCreatedObjects(CutInfo info, GameObject[] createdObjects, SurgicalMeshTarget[] targets, float separation)
        {
            if (createdObjects == null) return;
            for (int i = 0; i < createdObjects.Length; i++)
            {
                if (createdObjects[i] == null || targets[i] == null) continue;
                if (!targets[i].ApplyTranslation) continue;

                int     sign        = info.Sides[i] == 1 ? -1 : 1;
                Vector3 translation = sign * info.Plane.WorldNormal.normalized * separation;
                createdObjects[i].transform.position += translation;
            }
        }

        /// <summary>
        /// The materials the pieces of <paramref name="go"/> are drawn with: the bone's SHARED ones.
        ///
        /// ⚠ <b>NEVER <c>.materials</c> HERE.</b> Reading it clones every material onto the bone,
        /// and nothing owns the clones: the bone is about to be switched off or destroyed and the
        /// pieces only borrow them, so each cut left a set behind for the rest of the session. The
        /// pieces need nothing private — nothing in the project writes to a piece's material.
        /// </summary>
        public static Material[] GetMaterials(GameObject go)
        {
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null) return mr.sharedMaterials;
            var sr = go.GetComponent<SkinnedMeshRenderer>();
            if (sr != null) return sr.sharedMaterials;
            return new Material[0];
        }

        /// <inheritdoc cref="GetMeshInfo(SurgicalMeshTarget, out Mesh, out Matrix4x4[], out bool)"/>
        public static void GetMeshInfo(SurgicalMeshTarget target, out Mesh outMesh, out Matrix4x4[] outBindposes)
            => GetMeshInfo(target, out outMesh, out outBindposes, out _);

        /// <summary>
        /// The mesh a cut reads its geometry from, and whether the CALLER now owns it.
        ///
        /// A skinned bone is baked into a NEW mesh in its current pose
        /// (<paramref name="isTemporary"/> true): it belongs to whoever asked and must be destroyed
        /// once its arrays have been copied out, or every cut leaves a full copy of the bone behind.
        /// A plain mesh is handed over as the shared asset itself (never <c>filter.mesh</c>, which
        /// clones it) and must NOT be destroyed.
        /// </summary>
        public static void GetMeshInfo(SurgicalMeshTarget target, out Mesh outMesh, out Matrix4x4[] outBindposes,
                                       out bool isTemporary)
        {
            isTemporary = false;

            var filter = target.GetComponent<MeshFilter>();
            if (filter != null)
            {
                outMesh      = filter.sharedMesh;
                outBindposes = new Matrix4x4[0];
                return;
            }

            var skinned = target.GetComponent<SkinnedMeshRenderer>();
            if (skinned != null)
            {
                Mesh baked = new Mesh();
                skinned.BakeMesh(baked);
                baked.boneWeights = skinned.sharedMesh.boneWeights;
                outMesh     = baked;
                isTemporary = true;

                Matrix4x4 scaleInv = Matrix4x4.Scale(target.transform.localScale).inverse;
                Transform[] bones  = skinned.bones;   // the getter copies the array: read it once
                outBindposes = new Matrix4x4[bones.Length];
                bool failed = false;
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null) { failed = true; break; }
                    outBindposes[i] = bones[i].worldToLocalMatrix * target.transform.localToWorldMatrix * scaleInv;
                }
                if (failed) outBindposes = new Matrix4x4[0];
                return;
            }

            outMesh      = null;
            outBindposes = new Matrix4x4[0];
        }
    }
}
