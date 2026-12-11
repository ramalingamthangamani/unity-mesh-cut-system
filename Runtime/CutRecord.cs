using UnityEngine;

namespace MeshCutSystem
{
    /// <summary>
    /// Everything a cut left behind, reported by <see cref="CutterBase.CutLanded"/> once the
    /// pieces exist. With <see cref="CutterBase.PreserveTargets"/> on, <see cref="Original"/> is
    /// the pre-cut object switched off in place — the thing an undo switches back on. Without
    /// it, <see cref="Original"/> is null and the cut is permanent.
    /// </summary>
    public readonly struct CutRecord
    {
        public readonly CutterBase   Cutter;
        public readonly GameObject   Original;        // null = destroyed, cannot be undone
        public readonly GameObject[] Created;
        public readonly int          PrimaryIndex;
        public readonly GameObject[] PreviousPieces;  // the cutter's sweep list before this cut

        public CutRecord(CutterBase cutter, GameObject original, GameObject[] created,
                         int primaryIndex, GameObject[] previousPieces)
        {
            Cutter         = cutter;
            Original       = original;
            Created        = created ?? System.Array.Empty<GameObject>();
            PrimaryIndex   = primaryIndex;
            PreviousPieces = previousPieces ?? System.Array.Empty<GameObject>();
        }

        /// <summary>A cut can be taken back only if its original survived the cut.</summary>
        public bool IsReversible => Original != null;
    }
}
