using UnityEngine;

namespace MeshCutSystem
{
    public class CutVirtualMesh
    {
        public Vector3[]    Vertices;
        public Vector3[]    Normals;
        public Vector2[]    UVs;
        public int[]        Triangles;
        public BoneWeight[] BoneWeights;

        public int UniqueVerticesCount = -1;

        private int     _subMeshCount;
        private int[][] _subMeshIndices;
        private bool    _hasBoneWeight;

        public int  SubMeshCount  => _subMeshCount;
        public bool HasBoneWeight => _hasBoneWeight;

        public CutVirtualMesh() { }

        public CutVirtualMesh(Mesh mesh)
        {
            Vertices    = mesh.vertices;
            Normals     = mesh.normals;
            UVs         = mesh.uv;
            Triangles   = mesh.triangles;
            BoneWeights = mesh.boneWeights;

            _hasBoneWeight  = BoneWeights.Length > 0;
            _subMeshCount   = mesh.subMeshCount;
            _subMeshIndices = new int[_subMeshCount][];
            for (int i = 0; i < _subMeshCount; i++)
                _subMeshIndices[i] = mesh.GetIndices(i);
        }

        public int[] GetIndices(int index) => _subMeshIndices[index];

        public void SetIndices(int[][] indices)
        {
            _subMeshIndices = indices;
            _subMeshCount   = indices.Length;
        }

        public void FillUVs()
        {
            UVs = new Vector2[Vertices.Length];
        }
    }
}
