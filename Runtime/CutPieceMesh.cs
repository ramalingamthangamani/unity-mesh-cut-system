using UnityEngine;

namespace MeshCutSystem
{
    /// <summary>
    /// Makes a cut piece the OWNER of the mesh it was built from, so the mesh dies with it.
    ///
    /// <b>⚠ A MESH MADE IN CODE IS NOT FREED WHEN THE OBJECT DRAWING IT IS DESTROYED.</b> It is an
    /// asset with no file, and Unity keeps it until something destroys it or unused assets are
    /// unloaded — which an additive scene swap never does by itself. Every cut builds two or more
    /// of these; fragments expire after a few seconds, superseded pieces are swept and undone cuts
    /// are destroyed, and each of those left its geometry (and the collider cooked from it) in
    /// memory for the rest of the session.
    ///
    /// A piece that is merely switched OFF (the pre-cut snapshot an undo restores) is not
    /// destroyed, so its mesh is untouched — which is the point of the snapshot.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("")]   // added by CutMeshBuilder only
    public sealed class CutPieceMesh : MonoBehaviour
    {
        private Mesh _mesh;

        /// <summary>The mesh this piece will destroy with itself.</summary>
        public Mesh Mesh => _mesh;

        public void Own(Mesh mesh) => _mesh = mesh;

        private void OnDestroy() => Release();

        /// <summary>Destroy the owned mesh now. Safe to call twice.</summary>
        public void Release()
        {
            if (_mesh == null) return;

            if (Application.isPlaying) Destroy(_mesh);
            else                       DestroyImmediate(_mesh);
            _mesh = null;
        }
    }
}
