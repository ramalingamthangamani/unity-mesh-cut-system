namespace MeshCutSystem
{
    /// <summary>
    /// Which half of a resection a single cut keeps as the anchored PRIMARY, expressed
    /// against THAT CUT'S OWN plane normal.
    ///
    /// <see cref="SurgicalMeshTarget.PrimarySelection"/> is one setting on the mesh, so it
    /// can only give one answer for the whole bone. The 4-in-1 femoral block needs four
    /// different answers from four planes cutting the same femur — each keeps the half
    /// facing the bone's core — so the choice has to travel with the CUT, not the target.
    ///
    /// Sides map onto <see cref="CutInfo.Sides"/>: 0 = along +normal (Above), 1 = opposite
    /// (Below). Deliberately NOT <see cref="CutInfo.BT"/>, which is remapped through world
    /// Y and therefore flips if the leg is flexed or the femur rotated between cuts.
    /// </summary>
    public enum CutKeepSide
    {
        /// <summary>Defer to the target's own <c>PrimarySelection</c> rule (default — no behaviour change).</summary>
        UseTargetRule,

        /// <summary>Keep the piece on the +normal side of the plane.</summary>
        AbovePlane,

        /// <summary>Keep the piece on the −normal side of the plane.</summary>
        BelowPlane,
    }
}
