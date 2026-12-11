using System.Collections.Generic;
using UnityEngine;

namespace MeshCutSystem
{
    public class CutDynamicMesh
    {
        public List<Vector3>    Vertices    = new List<Vector3>();
        public List<Vector3>    Normals     = new List<Vector3>();
        public List<Vector2>    UVs         = new List<Vector2>();
        public List<int>        Triangles   = new List<int>();
        public List<BoneWeight> BoneWeights = new List<BoneWeight>();
        public List<List<int>>  SubIndices  = new List<List<int>>();

        public int   AmountOfClusters       = 0;
        public int   AmountOfUniqueVertices = -1;
        public int[] Cluster;
        public int[] SubMesh;

        private CutVirtualMesh _targetMesh;

        public void SetTargetMesh(CutVirtualMesh targetMesh) => _targetMesh = targetMesh;

        // Add triangle from the source VirtualMesh by index
        public void AddTriangle(int[] triangle, int sub)
        {
            int floor = Vertices.Count;
            for (int i = 0; i < 3; i++)
            {
                SubIndices[sub].Add(floor + i);
                Triangles.Add(floor + i);
                int idx = triangle[i];
                Vertices.Add(_targetMesh.Vertices[idx]);
                Normals.Add(_targetMesh.Normals[idx]);
                UVs.Add(_targetMesh.UVs[idx]);
                if (_targetMesh.HasBoneWeight)
                    BoneWeights.Add(_targetMesh.BoneWeights[idx]);
            }
        }

        // Add triangle copied from another CutDynamicMesh (cluster separation step)
        public void AddTriangle(int[] triangle, int sub, CutDynamicMesh parent)
        {
            int floor = Vertices.Count;
            for (int i = 0; i < 3; i++)
            {
                SubIndices[sub].Add(floor + i);
                Triangles.Add(floor + i);
                int idx = triangle[i];
                Vertices.Add(parent.Vertices[idx]);
                Normals.Add(parent.Normals[idx]);
                UVs.Add(parent.UVs[idx]);
                if (parent._targetMesh.HasBoneWeight)
                    BoneWeights.Add(parent.BoneWeights[idx]);
            }
        }

        // Add triangle with explicit vertex data (used for cut-face caps)
        public void AddTriangle(Vector3[] vertices, Vector3[] normals, Vector2[] uvs, BoneWeight[] boneWeights, Vector3 faceNormal, int submesh)
        {
            int floor = Vertices.Count;
            Vector3 cross = Vector3.Cross((vertices[1] - vertices[0]).normalized, (vertices[2] - vertices[0]).normalized);
            int[] order = Vector3.Dot(cross, faceNormal) >= 0 ? new[] { 0, 1, 2 } : new[] { 2, 1, 0 };

            for (int i = 0; i < 3; i++)
            {
                SubIndices[submesh].Add(floor + i);
                Triangles.Add(floor + i);
                int idx = order[i];
                Vertices.Add(vertices[idx]);
                Normals.Add(normals[idx]);
                UVs.Add(uvs[idx]);
                if (_targetMesh.HasBoneWeight)
                    BoneWeights.Add(boneWeights[idx]);
            }
        }
    }
}
