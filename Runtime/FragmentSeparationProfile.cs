using UnityEngine;

namespace MeshCutSystem
{
    /// <summary>
    /// How a RESECTED piece leaves the bone once a cut lands — the tunables behind
    /// <see cref="FragmentSeparation"/>.
    ///
    /// The motion copies what a surgeon sees when an offcut is lifted out of the wound: the piece
    /// first slides a short way straight off the cut face (along the cut NORMAL, so it visibly
    /// clears the resected surface without crossing the bone it came from), then is carried up and
    /// away with a slight turn, and shrinks out of sight. It replaces the old behaviour of a free
    /// gravity Rigidbody, which dropped the offcut through the limb or onto the drapes and left it
    /// lying there for <see cref="CutterBase.FragmentLifetime"/> seconds.
    ///
    /// ONE asset tunes every cutter: put it in a <c>Resources</c> folder named
    /// <see cref="ResourceName"/> and every <see cref="CutterBase"/> without its own profile uses
    /// it. With no asset at all the field initialisers below are the defaults.
    /// </summary>
    [CreateAssetMenu(menuName = "VRKneeSurgery/Cutting/Fragment Separation Profile", fileName = ResourceName)]
    public class FragmentSeparationProfile : ScriptableObject
    {
        /// <summary>The name a project-wide profile must carry inside a <c>Resources</c> folder.</summary>
        public const string ResourceName = "FragmentSeparationProfile";

        [Header("Beat")]
        [Tooltip("Seconds the cut piece rests in place after the cut lands, so the trainee SEES it is " +
                 "free before it moves.")]
        [Min(0f)] public float HoldSeconds = 0.15f;

        [Header("Lift off the cut face")]
        [Tooltip("Metres the piece slides straight off the resected surface, along the cut normal.")]
        [Min(0f)] public float LiftDistance = 0.02f;

        [Tooltip("Seconds the lift takes (eased out — quick start, gentle arrival).")]
        [Min(0.01f)] public float LiftSeconds = 0.4f;

        [Header("Carry away")]
        [Tooltip("Metres the piece travels after the lift, up and away from the bone.")]
        [Min(0f)] public float CarryDistance = 0.25f;

        [Tooltip("Seconds the carry takes (eased in and out).")]
        [Min(0.01f)] public float CarrySeconds = 0.9f;

        [Tooltip("How strongly the carry bends toward world UP, relative to the cut normal. 0 = straight " +
                 "out along the normal; 1 = halfway between the normal and up; larger = more upward.")]
        [Min(0f)] public float UpwardBias = 1.2f;

        [Tooltip("Degrees the piece turns over the course of the carry, about the axis across its path.")]
        public float TumbleDegrees = 35f;

        [Header("Vanish")]
        [Tooltip("Seconds at the END of the carry over which the piece shrinks to nothing. Overlaps " +
                 "the carry; clamped to its length.")]
        [Min(0f)] public float VanishSeconds = 0.35f;

        /// <summary>Total seconds from the cut landing to the piece being gone.</summary>
        public float TotalSeconds => HoldSeconds + LiftSeconds + CarrySeconds;
    }
}
