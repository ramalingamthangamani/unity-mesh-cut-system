using System.Collections.Generic;
using UnityEngine;

namespace MeshCutSystem
{
    public abstract class CutterBase : MonoBehaviour
    {
        [Tooltip("Distance the two cut pieces separate after cutting.")]
        public float    Separation              = 0.02f;
        [Tooltip("Destroy the original mesh object after cutting.")]
        public bool     DestroyTargets          = true;
        [Tooltip("Instead of destroying the original, switch it OFF in place and report it in CutLanded, "
               + "so a cut can be taken back by destroying the pieces and switching the original on again. "
               + "Off by default; a ResectionHistoryRecorder turns it on for the cutters it records.")]
        public bool     PreserveTargets         = false;
        [Tooltip("Keep only the pieces from the MOST RECENT cut; destroy fragments left over from earlier cuts. "
               + "Prevents the scene accumulating a long trail of halves.")]
        public bool     KeepOnlyLatestPieces    = true;
        [Tooltip("Use background threads to cut (strongly recommended).")]
        public bool     UseAsync                = true;
        [Tooltip("Meshes with fewer vertices than this threshold are suppressed.")]
        public int      VertexCreationThreshold = 0;
        [Tooltip("Seconds before a RESECTED piece (everything except the kept primary) is destroyed, "
               + "so successive cuts don't litter the scene with loose fragments and physics bodies. "
               + "0 = keep fragments forever.")]
        [Min(0f)]
        public float    FragmentLifetime        = 6f;
        public Material DefaultMaterial;

        [Tooltip("Lift every RESECTED piece off the cut face, carry it up and away and shrink it out of " +
                 "sight (FragmentSeparation), instead of leaving it to fall as a loose Rigidbody. Kept " +
                 "pieces and segmenting cuts (the PS box) are never touched.")]
        public bool     AnimateFragmentSeparation = true;
        [Tooltip("How the offcut leaves. Empty = the project-wide Resources/" + FragmentSeparationProfile.ResourceName +
                 " asset if there is one, else the profile's built-in defaults.")]
        public FragmentSeparationProfile SeparationSettings;

        // One fallback for every cutter: the Resources asset, or a runtime instance of the defaults.
        private static FragmentSeparationProfile _sharedSeparationProfile;
        private FragmentSeparationProfile SeparationProfile
        {
            get
            {
                if (SeparationSettings != null) return SeparationSettings;
                if (_sharedSeparationProfile == null)
                {
                    _sharedSeparationProfile = Resources.Load<FragmentSeparationProfile>(FragmentSeparationProfile.ResourceName);
                    if (_sharedSeparationProfile == null)
                    {
                        _sharedSeparationProfile = ScriptableObject.CreateInstance<FragmentSeparationProfile>();
                        _sharedSeparationProfile.hideFlags = HideFlags.HideAndDontSave;
                    }
                }
                return _sharedSeparationProfile;
            }
        }

        /// <summary>
        /// Which side of the plane THIS cutter keeps as the primary. The base default defers to
        /// the target's own <c>PrimarySelection</c>, so cutters that don't override it (the tool
        /// and mouse cutters) behave exactly as before.
        /// </summary>
        protected virtual CutKeepSide PrimaryKeepSide => CutKeepSide.UseTargetRule;

        /// <summary>
        /// When true this cutter SEGMENTS instead of resecting: every piece stays skinned,
        /// anchored and cuttable, and none is destroyed or left to fall. See
        /// <see cref="CutInfo.SegmentInPlace"/> for why the PS box needs it. Default false,
        /// so resecting cutters behave exactly as before.
        /// </summary>
        protected virtual bool SegmentInPlace => false;

        /// <summary>
        /// Opt in to volumetric classification of this cut's output. Return a convex
        /// <see cref="CutRegion"/> IN WORLD SPACE and <see cref="Cut"/> converts it into the
        /// target's local space, then <see cref="MeshCutter"/> classifies every island against it
        /// and publishes the verdicts on <see cref="CutInfo.RegionFits"/>.
        ///
        /// A plane cut is an infinite half-space, so a cutter chaining several planes to isolate a
        /// pocket cannot otherwise say which fragment is the pocket. This is the seam that lets it
        /// say so explicitly rather than by probe point and size guess.
        ///
        /// Called on the MAIN thread, once per cut, immediately before the work is queued — so it
        /// may read transforms freely. The struct it returns is then handed to the worker and must
        /// not reach back into any Unity object.
        ///
        /// The base returns false, so every cutter that does not override this behaves exactly as
        /// before: no region, no classification, no change to primary selection.
        /// </summary>
        protected virtual bool TryBuildCutRegion(SurgicalMeshTarget target, out CutRegion region)
        {
            region = default;
            return false;
        }

        public static bool ApplicationHasQuit { get; private set; } = true;
        public        bool CutterIsEnabled    { get; private set; }

        /// <summary>
        /// Raised on the main thread the moment the pieces of a cut EXIST — after
        /// <c>CreateGameObjects</c>, which is a frame or more after the cut was requested. The
        /// per-cutter "completed" events fire at request time (and fire even for a cut the worker
        /// then fails), so anything that must act on real geometry listens here.
        /// </summary>
        public event System.Action<CutRecord> CutLanded;

        /// <summary>True while a cut this cutter requested has not yet produced (or failed to
        /// produce) its pieces. Nothing may undo under the worker.</summary>
        public bool HasCutInFlight => !ReferenceEquals(_claimedTarget, null);

        // Targets with a cut already queued or running. Cutting is async and finishes by
        // DESTROYING the target, so two cutters firing on the same mesh in the same frame
        // (four 4-in-1 planes can dwell out together) would race to destroy it and produce
        // garbage. Static: the guard has to hold ACROSS cutter instances, not within one.
        private static readonly HashSet<SurgicalMeshTarget> _cutsInFlight = new HashSet<SurgicalMeshTarget>();

        // The target THIS cutter currently holds a claim on. Stop() can kill the worker while a
        // cut is still queued, in which case OnCut never fires and the claim would otherwise
        // strand the bone as permanently uncuttable — OnDisable releases it instead.
        private SurgicalMeshTarget      _claimedTarget;

        private AsyncCutWorker          _worker;
        private bool                    _initialized;
        private readonly List<GameObject> _previousCutPieces = new List<GameObject>();
        private readonly List<CutInfo>  _successes  = new List<CutInfo>();
        private readonly List<CutInfo>  _fails      = new List<CutInfo>();
        private readonly Queue<CutInfo> _qSuccesses = new Queue<CutInfo>();
        private readonly Queue<CutInfo> _qFails     = new Queue<CutInfo>();

        AsyncCutWorker Worker
        {
            get
            {
                if (_worker == null && !_initialized)
                {
                    _initialized = true;
                    _worker      = new AsyncCutWorker(this);
                    _worker.OnCut += OnCutResult;
                }
                return _worker;
            }
        }

        void Awake()             => ApplicationHasQuit = false;
        void OnEnable()          => CutterIsEnabled = true;
        /// <summary>
        /// Tear the worker down and give back any in-flight claim. PROTECTED VIRTUAL, not private:
        /// Unity dispatches a message to the most-derived declaration only, so a subclass that
        /// declared its own private <c>OnDisable</c> used to HIDE this one — the worker leaked and
        /// a queued cut's claim stranded its bone as uncuttable. Override and call base.
        /// </summary>
        protected virtual void OnDisable() { CutterIsEnabled = false; ReleaseClaim(); _worker?.Stop(); _worker = null; _initialized = false; }
        void OnApplicationQuit() { ApplicationHasQuit = true; _worker?.Stop(); }

        protected virtual void Update()
        {
            lock (_successes)
            {
                foreach (var i in _successes) _qSuccesses.Enqueue(i);
                _successes.Clear();
            }
            while (_qSuccesses.Count > 0)
            {
                var info = _qSuccesses.Dequeue();
                info.OnCut?.Invoke(true, info);
                CreateGameObjects(info);
            }

            lock (_fails)
            {
                foreach (var i in _fails) _qFails.Enqueue(i);
                _fails.Clear();
            }
            while (_qFails.Count > 0)
            {
                var info = _qFails.Dequeue();
                // Release the in-flight claim: the target survived, so it must stay cuttable.
                ReleaseClaim(info.Target);
                info.OnCut?.Invoke(false, info);
            }
        }

        /// <summary>
        /// Request a cut. Returns whether it was ACCEPTED (queued or run) — false for an inactive
        /// target or one another cut already holds. ⚠ Accepted is not landed: the worker can still
        /// fail it, which <paramref name="onCut"/> reports with <c>success == false</c>.
        /// </summary>
        public bool Cut(SurgicalMeshTarget target, Vector3 worldPosition, Vector3 worldNormal,
                        OnCutDelegate onCut = null, OnCreatedDelegate onCreated = null)
        {
            if (target == null || !target.isActiveAndEnabled) return false;

            // One cut per target at a time — see _cutsInFlight.
            if (!_cutsInFlight.Add(target)) return false;
            _claimedTarget = target;

            Matrix4x4 w2l = target.transform.worldToLocalMatrix;
            if (target.RequireLocal)
                w2l = Matrix4x4.Scale(target.transform.lossyScale) * w2l;

            Vector3 localPos    = w2l * new Vector4(worldPosition.x, worldPosition.y, worldPosition.z, 1f);
            Vector3 localNormal = (w2l.inverse.transpose * new Vector4(worldNormal.x, worldNormal.y, worldNormal.z, 0f)).normalized;

            var plane = new CutPlane(localPos, localNormal, worldPosition, worldNormal);
            var info  = new CutInfo(target, plane, onCut, onCreated);

            // Carry THIS cutter's keep-side with the cut, so several planes can resect the same
            // bone and each keep a different half (the 4-in-1 femoral block).
            info.KeepSide       = PrimaryKeepSide;
            info.SegmentInPlace = SegmentInPlace;

            // Volumetric classification, for cutters that opt in. The region MUST be converted with
            // the same w2l built above, lossy-scale compensation and all: CutVirtualMesh vertices
            // live in that space, and these leg bones run at ~100x, so a region converted with the
            // plain worldToLocalMatrix lands metres away from the mesh. Every containment test then
            // answers Outside, no exception is thrown, and the fallback path fires silently.
            if (TryBuildCutRegion(target, out CutRegion worldRegion) && worldRegion.IsValid)
            {
                info.Region    = worldRegion.ToSpace(w2l);
                info.HasRegion = info.Region.IsValid;
            }

            if (!UseAsync)
            {
                var watch  = System.Diagnostics.Stopwatch.StartNew();
                var cutter = new MeshCutter();
                var result = cutter.Cut(ref info);
                info.CreatedMeshes = result;
                OnCutResult(result != null, info);
                watch.Stop();
                Debug.Log($"MeshCutSystem: Sync cut -> {(result != null ? result.Length + " meshes" : "no cut")} in {watch.ElapsedMilliseconds}ms");
            }
            else
            {
                Worker.Enqueue(info);
            }
            return true;
        }

        /// <summary>
        /// Perform the cut synchronously and instantiate game objects immediately on the main thread.
        /// Used for SKIP fulfilment where the calling step may advance and disable this component
        /// in the exact same frame.
        /// </summary>
        public bool CutSynchronous(SurgicalMeshTarget target, Vector3 worldPosition, Vector3 worldNormal,
                                   OnCutDelegate onCut = null, OnCreatedDelegate onCreated = null)
        {
            if (target == null) return false;
            if (target.gameObject.activeInHierarchy && !target.enabled)
                target.enabled = true;
            if (!target.isActiveAndEnabled) return false;

            // Clear any stale claim on this target so a forced synchronous cut is never refused
            _cutsInFlight.Remove(target);
            _cutsInFlight.Add(target);
            _claimedTarget = target;

            Matrix4x4 w2l = target.transform.worldToLocalMatrix;
            if (target.RequireLocal)
                w2l = Matrix4x4.Scale(target.transform.lossyScale) * w2l;

            Vector3 localPos    = w2l * new Vector4(worldPosition.x, worldPosition.y, worldPosition.z, 1f);
            Vector3 localNormal = (w2l.inverse.transpose * new Vector4(worldNormal.x, worldNormal.y, worldNormal.z, 0f)).normalized;

            var plane = new CutPlane(localPos, localNormal, worldPosition, worldNormal);
            var info  = new CutInfo(target, plane, onCut, onCreated);

            info.KeepSide       = PrimaryKeepSide;
            info.SegmentInPlace = SegmentInPlace;

            if (TryBuildCutRegion(target, out CutRegion worldRegion) && worldRegion.IsValid)
            {
                info.Region    = worldRegion.ToSpace(w2l);
                info.HasRegion = info.Region.IsValid;
            }

            // Diagnostic trace immediately before MeshCutter.Cut
            var rend = target.GetComponent<Renderer>();
            string boundsStr = rend != null 
                ? $"center={rend.bounds.center:F4}, min={rend.bounds.min:F4}, max={rend.bounds.max:F4}, size={rend.bounds.size:F4}" 
                : "no renderer";

            int side0Count = 0, side1Count = 0;
            float minDot = float.MaxValue, maxDot = float.MinValue;
            if (info.VirtualMesh != null && info.VirtualMesh.Vertices != null)
            {
                for (int i = 0; i < info.VirtualMesh.Vertices.Length; i++)
                {
                    int s = plane.GetSide(info.VirtualMesh.Vertices[i]);
                    if (s == 0) side0Count++; else side1Count++;
                    float dot = Vector3.Dot(localNormal, info.VirtualMesh.Vertices[i] - localPos);
                    if (dot < minDot) minDot = dot;
                    if (dot > maxDot) maxDot = dot;
                }
            }

            Debug.Log($"[CUT_TRACE] Target: '{target.name}', activeInHierarchy={target.gameObject.activeInHierarchy}, enabled={target.enabled}, " +
                      $"worldPos={target.transform.position:F4}, worldRot={target.transform.rotation.eulerAngles:F2}, lossyScale={target.transform.lossyScale:F4}, RequireLocal={target.RequireLocal}\n" +
                      $"[CUT_TRACE] Renderer Bounds: {boundsStr}\n" +
                      $"[CUT_TRACE] Cutting Plane: worldPos={worldPosition:F4}, worldNormal={worldNormal:F4}, planeRot={transform.rotation.eulerAngles:F2}\n" +
                      $"[CUT_TRACE] Plane Local: localPos={localPos:F4}, localNormal={localNormal:F4}\n" +
                      $"[CUT_TRACE] Intersection: side0={side0Count}, side1={side1Count}, totalVerts={info.VirtualMesh?.Vertices?.Length ?? 0}, minDot={minDot:F4}, maxDot={maxDot:F4}, intersects={(side0Count > 0 && side1Count > 0)}");

            var watch  = System.Diagnostics.Stopwatch.StartNew();
            var cutter = new MeshCutter();
            var result = cutter.Cut(ref info);
            info.CreatedMeshes = result;
            watch.Stop();

            bool success = result != null && result.Length > 0;
            if (success)
            {
                Debug.Log($"[Cutter] Sync cut SUCCEEDED for '{info.TargetName}' -> {result.Length} mesh(es) in {watch.ElapsedMilliseconds}ms.");
                // Create game objects, colliders, and retire target FIRST so the resected bone state
                // physically exists and persists before completion events fire or steps advance.
                CreateGameObjects(info);
                info.OnCut?.Invoke(true, info);
            }
            else
            {
                Debug.LogWarning($"[Cutter] Sync cut FAILED for '{info.TargetName}'.");
                ReleaseClaim(target);
                info.OnCut?.Invoke(false, info);
            }

            return success;
        }

        protected virtual void CreateGameObjects(CutInfo info)
        {
            CutCreationData cData = CutMeshBuilder.CreateObjects(info, DefaultMaterial, VertexCreationThreshold);

            // The source target is about to be replaced by its pieces — release the in-flight
            // claim so the piece that survives can be cut again by the next plane.
            ReleaseClaim(info.Target);

            // What the previous cut left behind, BEFORE this cut's sweep — an undo of this cut
            // hands it back so the sweep after the NEXT cut still knows what to clear.
            GameObject[] previousPieces = _previousCutPieces.ToArray();

            GameObject preserved = null;
            if (info.Target != null)
            {
                GameObject root = info.Target.GameobjectRoot != null
                    ? info.Target.GameobjectRoot
                    : info.Target.gameObject;

                if (PreserveTargets)
                {
                    // Retired IN PLACE: same parent, same pose, switched off. A skinned piece's
                    // renderer binds by bone reference, not by parent, so nothing else moves — and
                    // switching it back on later is the whole of "undo the cut".
                    root.SetActive(false);
                    preserved = root;
                }
                else if (DestroyTargets)
                {
                    info.Target.transform.position = new Vector3(0, -10000, 0);
                    if (Application.isPlaying) Destroy(root, 0);
                    else DestroyImmediate(root);
                }
            }

            // Segmenting divides one mesh into parts that must ALL survive — the retained
            // condyles of a PS box prep are pieces of an earlier cut, so the usual "keep only
            // the latest" sweep would delete the bone the previous plane just separated.
            if (KeepOnlyLatestPieces && !info.SegmentInPlace)
            {
                // Destroy the leftover fragments from the previous cut (the source piece
                // is already handled by DestroyTargets above; double-destroy is harmless).
                foreach (var go in _previousCutPieces)
                {
                    if (go != null && go != preserved)
                    {
                        if (Application.isPlaying) Destroy(go);
                        else DestroyImmediate(go);
                    }
                }
                _previousCutPieces.Clear();

                // Remember only this cut's SKINNED (kept/primary) pieces so the next cut can
                // clear them. Resected pieces that detached as Rigidbodies are left alone so
                // they fall away and remain in the scene.
                if (cData != null)
                    foreach (var go in cData.CreatedObjects)
                        if (go != null && go.GetComponentInChildren<SkinnedMeshRenderer>() != null)
                            _previousCutPieces.Add(go);
            }

            if (cData != null)
            {
                for (int i = 0; i < cData.CreatedObjects.Length; i++)
                {
                    if (cData.CreatedObjects[i] == null)
                    {
                        Debug.Log("MeshCutSystem: Object suppressed by VertexCreationThreshold.");
                        continue;
                    }

                    // Timed cleanup for RESECTED pieces so four sequential cuts don't leave four
                    // loose fragments (and four rigidbodies) lying in the wound. Keyed on the
                    // primary INDEX, not on "has no SkinnedMeshRenderer": the builder's
                    // primaryButNotSkinned fallback yields an unskinned primary that must survive.
                    // Same reason: when segmenting there ARE no fragments — every piece is
                    // retained bone, so nothing is put on a destruction timer. The one piece
                    // that does come out (the enclosed box block) is removed deliberately by
                    // the caller, not by this timeout.
                    if (FragmentLifetime > 0f && i != cData.PrimaryIndex && !info.SegmentInPlace && Application.isPlaying)
                        Destroy(cData.CreatedObjects[i], FragmentLifetime);
                }
            }

            info.OnCreated?.Invoke(info, cData);

            CutLanded?.Invoke(new CutRecord(this, preserved,
                                            cData != null ? cData.CreatedObjects : System.Array.Empty<GameObject>(),
                                            cData != null ? cData.PrimaryIndex : -1,
                                            previousPieces));

            // Last, so every listener above saw the pieces exactly as built.
            if (AnimateFragmentSeparation && Application.isPlaying && cData != null && info.Plane != null)
                SeparateFragments(info, cData);
        }

        /// <summary>
        /// Send every RESECTED piece of this cut off the bone (<see cref="FragmentSeparation"/>).
        ///
        /// ⚠ <b>A resected piece is one that was built UNSKINNED and is not the primary.</b> The index
        /// alone is not enough: a region cut keeps every piece it did not enclose skinned and anchored
        /// (retained bone), and those must never move. A segmenting cut has no fragments at all.
        /// </summary>
        private void SeparateFragments(CutInfo info, CutCreationData cData)
        {
            if (info.SegmentInPlace) return;

            GameObject kept = cData.PrimaryIndex >= 0 && cData.PrimaryIndex < cData.CreatedObjects.Length
                ? cData.CreatedObjects[cData.PrimaryIndex]
                : null;

            for (int i = 0; i < cData.CreatedObjects.Length; i++)
            {
                GameObject piece = cData.CreatedObjects[i];
                if (piece == null || i == cData.PrimaryIndex) continue;
                if (piece.GetComponentInChildren<SkinnedMeshRenderer>() != null) continue;

                FragmentSeparation.Begin(piece, info.Plane.WorldPosition, info.Plane.WorldNormal,
                                         kept, SeparationProfile);
            }
        }

        /// <summary>Hand back the "previous pieces" bookkeeping an undone cut had replaced.</summary>
        public void RestorePreviousPieces(IEnumerable<GameObject> pieces)
        {
            _previousCutPieces.Clear();
            if (pieces == null) return;
            foreach (GameObject go in pieces)
                if (go != null) _previousCutPieces.Add(go);
        }

        /// <summary>
        /// Drop the in-flight claim on <paramref name="target"/>. Comparisons use ReferenceEquals
        /// deliberately: once the target is destroyed Unity's == overload reports it as null, but
        /// the managed wrapper still hashes and equates by instance id — so a `!= null` guard here
        /// would skip the removal and leak the entry, leaving that bone uncuttable for good.
        /// </summary>
        private void ReleaseClaim(SurgicalMeshTarget target)
        {
            if (ReferenceEquals(target, null)) return;
            _cutsInFlight.Remove(target);
            if (ReferenceEquals(_claimedTarget, target)) _claimedTarget = null;
        }

        /// <summary>Release whatever claim this cutter still holds — used when the worker is torn
        /// down with a cut still queued, so the pending result can never arrive to release it.</summary>
        private void ReleaseClaim()
        {
            if (ReferenceEquals(_claimedTarget, null)) return;
            _cutsInFlight.Remove(_claimedTarget);
            _claimedTarget = null;
        }

        void OnCutResult(bool success, CutInfo info)
        {
            // NOTE: OnCutResult runs on the async worker thread, so we must NOT touch any Unity
            // main-thread-only API here — that includes Object.name AND passing a Unity Object as
            // the Debug context arg (both call GetName). Use the name captured on the main thread.
            string name = info.TargetName;
            if (success) Debug.Log($"[Cutter] Cut SUCCEEDED for '{name}' -> {info.CreatedMeshes?.Length ?? 0} mesh(es).");
            else         Debug.LogWarning($"[Cutter] Cut FAILED for '{name}' — plane missed the mesh or produced only one side (common when a re-cut's plane is in the wrong space).");

            if (success) lock (_successes) _successes.Add(info);
            else         lock (_fails)     _fails.Add(info);
        }
    }
}
