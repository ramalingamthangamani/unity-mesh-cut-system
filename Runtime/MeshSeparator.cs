using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace MeshCutSystem
{
    class VertexInfo
    {
        public List<int>     VertexOccasions  = new List<int>();
        public List<int>     SubmeshOccasions = new List<int>();
        public List<Vector3> Neighbors        = new List<Vector3>();

        public VertexInfo(int vertexIndex, int submeshIndex)
        {
            VertexOccasions.Add(vertexIndex);
            SubmeshOccasions.Add(submeshIndex);
        }
    }

    public static class MeshSeparator
    {
        public static CutVirtualMesh[] GetVirtualMeshes(CutDynamicMesh mesh, bool separateByClusters)
        {
            if (!separateByClusters)
                return new[] { Build(mesh) };

            FloodFill(mesh);

            int clusters     = mesh.AmountOfClusters;
            int subMeshCount = mesh.SubIndices.Count;

            CutDynamicMesh[] parts = new CutDynamicMesh[clusters];
            for (int i = 0; i < clusters; i++)
            {
                parts[i] = new CutDynamicMesh();
                for (int j = 0; j < subMeshCount; j++)
                    parts[i].SubIndices.Add(new List<int>());
            }

            var  triangles = mesh.Triangles;
            int[] tri      = new int[3];
            for (int i = 0; i < triangles.Count; i += 3)
            {
                tri[0] = triangles[i];
                tri[1] = triangles[i + 1];
                tri[2] = triangles[i + 2];

                int cluster = mesh.Cluster[tri[0]];
                int sub     = mesh.SubMesh[tri[0]];
                try { parts[cluster].AddTriangle(tri, sub, mesh); }
                catch (IndexOutOfRangeException e) { Debug.LogError(e); }
            }

            var result = new CutVirtualMesh[clusters];
            for (int i = 0; i < clusters; i++)
                result[i] = Build(parts[i]);
            return result;
        }

        static void FloodFill(CutDynamicMesh mesh)
        {
            int[][] allSubs = new int[mesh.SubIndices.Count][];
            for (int i = 0; i < allSubs.Length; i++)
                allSubs[i] = mesh.SubIndices[i].ToArray();

            Vector3[] verts  = mesh.Vertices.ToArray();
            var       unique = new Dictionary<Vector3, VertexInfo>();

            for (int sub = 0; sub < allSubs.Length; sub++)
            {
                int[] idx = allSubs[sub];
                for (int i = 0; i < idx.Length; i++)
                {
                    int     vi = idx[i];
                    Vector3 v  = verts[vi];
                    if (!unique.ContainsKey(v)) unique[v] = new VertexInfo(vi, sub);
                    else { unique[v].VertexOccasions.Add(vi); unique[v].SubmeshOccasions.Add(sub); }
                }
            }

            foreach (var entry in unique)
            {
                var occ = entry.Value.VertexOccasions;
                var nbr = entry.Value.Neighbors;
                for (int j = 0; j < occ.Count; j++)
                {
                    int     vi = occ[j];
                    int     r  = vi % 3;
                    Vector3 b, c;
                    switch (r)
                    {
                        case 0:  b = verts[vi + 1]; c = verts[vi + 2]; break;
                        case 1:  b = verts[vi - 1]; c = verts[vi + 1]; break;
                        default: b = verts[vi - 2]; c = verts[vi - 1]; break;
                    }
                    if (!nbr.Contains(b)) nbr.Add(b);
                    if (!nbr.Contains(c)) nbr.Add(c);
                }
            }

            int[] cluster = new int[verts.Length];
            int[] subMesh  = new int[verts.Length];
            for (int i = 0; i < verts.Length; i++) { cluster[i] = -1; subMesh[i] = -1; }

            var unvisited = unique.Keys.ToList();
            var visited   = new List<Vector3>();
            var gray      = new List<Vector3>();

            int group = 0;
            while (unvisited.Count > 0)
            {
                gray.Add(unvisited[0]);
                while (gray.Count > 0)
                {
                    Vector3 pop = gray[0];
                    gray.RemoveAt(0);
                    unvisited.Remove(pop);
                    visited.Add(pop);

                    foreach (var n in unique[pop].Neighbors)
                        if (!visited.Contains(n) && !gray.Contains(n)) gray.Add(n);

                    var info = unique[pop];
                    for (int i = 0; i < info.VertexOccasions.Count; i++)
                    {
                        cluster[info.VertexOccasions[i]]  = group;
                        subMesh[info.VertexOccasions[i]]   = info.SubmeshOccasions[i];
                    }
                }
                group++;
                if (unvisited.Count > 0) { visited.Clear(); gray.Clear(); }
            }

            mesh.AmountOfClusters       = group;
            mesh.AmountOfUniqueVertices = visited.Count;
            mesh.Cluster                = cluster;
            mesh.SubMesh                = subMesh;
        }

        static CutVirtualMesh Build(CutDynamicMesh d)
        {
            int[][] subs = new int[d.SubIndices.Count][];
            for (int i = 0; i < subs.Length; i++)
                subs[i] = d.SubIndices[i].ToArray();

            var vm = new CutVirtualMesh
            {
                Vertices            = d.Vertices.ToArray(),
                Triangles           = d.Triangles.ToArray(),
                Normals             = d.Normals.ToArray(),
                UVs                 = d.UVs.ToArray(),
                BoneWeights         = d.BoneWeights.ToArray(),
                UniqueVerticesCount = d.AmountOfUniqueVertices,
            };
            vm.SetIndices(subs);
            return vm;
        }
    }
}
