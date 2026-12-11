using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace MeshCutSystem
{
    public class MeshCutter
    {
        class CutData
        {
            public CutVirtualMesh   TargetMesh;
            public CutPlane         Plane;
            public CutDynamicMesh[] Sides           = new CutDynamicMesh[2];
            public List<Vector3>    AddedVertices   = new List<Vector3>();
            public List<BoneWeight> AddedBoneWeights = new List<BoneWeight>();

            public CutData(CutVirtualMesh mesh, CutPlane plane)
            {
                TargetMesh = mesh;
                Plane      = plane;
                for (int i = 0; i < 2; i++)
                {
                    Sides[i] = new CutDynamicMesh();
                    Sides[i].SetTargetMesh(mesh);
                }
            }
        }

        public CutVirtualMesh[] Cut(ref CutInfo info)
        {
            var  plane             = info.Plane;
            bool separateMeshes    = info.Target.SeparateMeshes;
            bool largestClusterOnly = info.Target.LargestClusterOnly;
            int  keepClusters      = Mathf.Max(1, info.Target.KeepClusterCount);
            var  targetMesh     = info.VirtualMesh;

            if (targetMesh.UVs.Length == 0)
                targetMesh.FillUVs();

            CutData data = new CutData(targetMesh, plane);

            int   subMeshCount = targetMesh.SubMeshCount;
            int[] sides        = new int[3];
            int[] triangle     = new int[3];

            for (int sub = 0; sub < subMeshCount; sub++)
            {
                int[] indices = targetMesh.GetIndices(sub);
                for (int i = 0; i < 2; i++)
                    data.Sides[i].SubIndices.Add(new List<int>());

                for (int i = 0; i < indices.Length; i += 3)
                {
                    triangle[0] = indices[i];
                    triangle[1] = indices[i + 1];
                    triangle[2] = indices[i + 2];

                    sides[0] = plane.GetSide(targetMesh.Vertices[triangle[0]]);
                    sides[1] = plane.GetSide(targetMesh.Vertices[triangle[1]]);
                    sides[2] = plane.GetSide(targetMesh.Vertices[triangle[2]]);

                    if (sides[0] == sides[1] && sides[0] == sides[2])
                        data.Sides[sides[0]].AddTriangle(triangle, sub);
                    else
                        CutTriangle(sub, sides, triangle, data);
                }
            }

            if (data.Sides[0].Vertices.Count == 0 || data.Sides[1].Vertices.Count == 0)
                return null;

            for (int i = 0; i < 2; i++)
                data.Sides[i].SubIndices.Add(new List<int>());

            CreateFaces(data, ref info);

            CutVirtualMesh[][] separated = new CutVirtualMesh[2][];
            for (int i = 0; i < 2; i++)
            {
                var clusters = MeshSeparator.GetVirtualMeshes(data.Sides[i], separateMeshes);
                // Keep the N biggest islands per side (primary + extras); discard smaller debris.
                separated[i] = (largestClusterOnly && clusters.Length > keepClusters)
                    ? clusters.OrderByDescending(m => m.Vertices.Length).Take(keepClusters).ToArray()
                    : clusters;
            }

            CutVirtualMesh[] meshes = separated[0].Concat(separated[1]).ToArray();

            info.Sides = new int[meshes.Length];
            info.BT    = new int[meshes.Length];
            int topSide = info.Plane.WorldNormal.y < 0 ? 1 : 0;

            // Classified HERE, after the separation and the LargestClusterOnly truncation above, so
            // the verdicts index the FINAL meshes array exactly as Sides and BT do. Doing it any
            // earlier would number islands that no longer exist. Worker-thread safe by
            // construction: CutRegion is pure Vector3 math over vertices we already own.
            bool classify = info.HasRegion && info.Region.IsValid;
            if (classify)
            {
                info.RegionFits        = new RegionFit[meshes.Length];
                info.RegionInsideCount = new int[meshes.Length];
                info.RegionInside      = new float[meshes.Length];
            }

            for (int i = 0; i < meshes.Length; i++)
            {
                info.Sides[i] = i < separated[0].Length ? 0 : 1;
                info.BT[i]    = info.Sides[i] == topSide ? 1 : 0;

                if (!classify) continue;

                info.RegionFits[i]        = info.Region.Classify(meshes[i].Vertices, out int inside);
                info.RegionInsideCount[i] = inside;

                int verts = meshes[i].Vertices != null ? meshes[i].Vertices.Length : 0;
                info.RegionInside[i] = verts > 0 ? inside / (float)verts : 0f;
            }

            return meshes;
        }

        void CutTriangle(int submesh, int[] sides, int[] triangle, CutData data)
        {
            Vector3[,]    vertices    = new Vector3[3, 2];
            Vector3[,]    normals     = new Vector3[3, 2];
            Vector2[,]    uvs         = new Vector2[3, 2];
            BoneWeight[,] boneWeights = new BoneWeight[3, 2];
            bool[] didSet = new bool[2];
            bool   hasBW  = data.TargetMesh.HasBoneWeight;

            for (int i = 0; i < 3; i++)
            {
                int idx  = triangle[i];
                int side = sides[i];

                if (!didSet[side])
                {
                    didSet[side] = true;
                    for (int j = 0; j < 2; j++)
                    {
                        vertices[side, j]   = data.TargetMesh.Vertices[idx];
                        normals[side, j]    = data.TargetMesh.Normals[idx];
                        uvs[side, j]        = data.TargetMesh.UVs[idx];
                        if (hasBW) boneWeights[side, j] = data.TargetMesh.BoneWeights[idx];
                    }
                }
                else
                {
                    vertices[side, 1]   = data.TargetMesh.Vertices[idx];
                    normals[side, 1]    = data.TargetMesh.Normals[idx];
                    uvs[side, 1]        = data.TargetMesh.UVs[idx];
                    if (hasBW) boneWeights[side, 1] = data.TargetMesh.BoneWeights[idx];
                }
            }

            for (int i = 0; i < 2; i++)
            {
                data.Plane.Raycast(new Ray(vertices[0, i], (vertices[1, i] - vertices[0, i]).normalized), out float dist);
                float edgeLen = (vertices[1, i] - vertices[0, i]).magnitude;

                // Guard the interpolation factor. A degenerate straddle-edge (the two vertices
                // coincide, common on thin skinned meshes baked every frame) gives edgeLen == 0,
                // so dist/edgeLen would be 0/0 = NaN. That NaN propagates into the new vertex and
                // later throws a KeyNotFoundException('(NaN, NaN, NaN)') in MeshSeparator.FloodFill,
                // aborting the whole async cut — i.e. the cut silently fails. Fall back to the
                // shared endpoint (t = 0) and keep t finite and in-range.
                float t = edgeLen > 1e-8f ? dist / edgeLen : 0f;
                if (!float.IsFinite(t)) t = 0f;
                t = Mathf.Clamp01(t);

                vertices[2, i]    = Vector3.Lerp(vertices[0, i], vertices[1, i], t);
                normals[2, i]     = Vector3.Lerp(normals[0, i], normals[1, i], t);
                uvs[2, i]         = Vector2.Lerp(uvs[0, i], uvs[1, i], t);
                boneWeights[2, i] = new BoneWeight();

                if (hasBW)
                {
                    boneWeights[2, i].boneIndex0 = boneWeights[0, i].boneIndex0;
                    boneWeights[2, i].boneIndex1 = boneWeights[0, i].boneIndex1;
                    boneWeights[2, i].boneIndex2 = boneWeights[0, i].boneIndex2;
                    boneWeights[2, i].boneIndex3 = boneWeights[0, i].boneIndex3;
                    boneWeights[2, i].weight0 = Mathf.Lerp(boneWeights[0, i].weight0, boneWeights[1, i].weight0, t);
                    boneWeights[2, i].weight1 = Mathf.Lerp(boneWeights[0, i].weight1, boneWeights[1, i].weight1, t);
                    boneWeights[2, i].weight2 = Mathf.Lerp(boneWeights[0, i].weight2, boneWeights[1, i].weight2, t);
                    boneWeights[2, i].weight3 = Mathf.Lerp(boneWeights[0, i].weight3, boneWeights[1, i].weight3, t);
                    data.AddedBoneWeights.Add(boneWeights[2, i]);
                }

                data.AddedVertices.Add(vertices[2, i]);
            }

            int singularSide = vertices[1, 0] == vertices[1, 1] ? 1 : 0;

            for (int i = 0; i < 2; i++)
            {
                data.Sides[i].AddTriangle(
                    new[] { vertices[i, 0], vertices[2, 0], vertices[2, 1] },
                    new[] { normals[i, 0],  normals[2, 0],  normals[2, 1]  },
                    new[] { uvs[i, 0],      uvs[2, 0],      uvs[2, 1]      },
                    new[] { boneWeights[i, 0], boneWeights[2, 0], boneWeights[2, 1] },
                    normals[2, 0],
                    submesh
                );

                if (singularSide != i)
                {
                    data.Sides[i].AddTriangle(
                        new[] { vertices[i, 0], vertices[i, 1], vertices[2, 1] },
                        new[] { normals[i, 0],  normals[i, 1],  normals[2, 1]  },
                        new[] { uvs[i, 0],      uvs[i, 1],      uvs[2, 1]      },
                        new[] { boneWeights[i, 0], boneWeights[i, 1], boneWeights[2, 1] },
                        normals[2, 1],
                        submesh
                    );
                }
            }
        }

        void CreateFaces(CutData data, ref CutInfo info)
        {
            bool          hasBW   = data.TargetMesh.HasBoneWeight;
            List<Vector3> visited = new List<Vector3>();
            int           length  = data.AddedVertices.Count;

            try
            {
                for (int i = 0; i < length; i++)
                {
                    if (visited.Contains(data.AddedVertices[i])) continue;

                    var fVerts = new List<Vector3>();
                    var fBW    = new List<BoneWeight>();

                    for (int j = 0; j < 2; j++)
                    {
                        int idx = (i + j) % length;
                        visited.Add(data.AddedVertices[idx]);
                        fVerts.Add(data.AddedVertices[idx]);
                        if (hasBW) fBW.Add(data.AddedBoneWeights[idx]);
                    }

                    bool loopDone = false;
                    while (!loopDone)
                    {
                        loopDone = true;
                        for (int k = 0; k < data.AddedVertices.Count; k += 2)
                        {
                            Vector3 last = fVerts[fVerts.Count - 1];
                            if (data.AddedVertices[k] == last && !visited.Contains(data.AddedVertices[k + 1]))
                            {
                                loopDone = false;
                                visited.Add(data.AddedVertices[k + 1]);
                                fVerts.Add(data.AddedVertices[k + 1]);
                                if (hasBW) fBW.Add(data.AddedBoneWeights[k + 1]);
                            }
                            else if (data.AddedVertices[k + 1] == last && !visited.Contains(data.AddedVertices[k]))
                            {
                                loopDone = false;
                                visited.Add(data.AddedVertices[k]);
                                fVerts.Add(data.AddedVertices[k]);
                                if (hasBW) fBW.Add(data.AddedBoneWeights[k]);
                            }
                        }
                    }

                    FillFace(data, fVerts, fBW, ref info);
                }
            }
            catch (ArgumentOutOfRangeException e)
            {
                Debug.LogError(e);
            }
        }

        void FillFace(CutData data, List<Vector3> fVerts, List<BoneWeight> fBW, ref CutInfo info)
        {
            bool       hasBW        = data.TargetMesh.HasBoneWeight;
            Vector3    center       = GetCenter(fVerts);
            BoneWeight centerWeight = hasBW ? GetBoneWeightCenter(fBW) : new BoneWeight();

            info.LocalFaceCenters.Add(center);

            Vector3 up   = new Vector3(data.Plane.LocalNormal.y, -data.Plane.LocalNormal.x, data.Plane.LocalNormal.z);
            Vector3 left = Vector3.Cross(data.Plane.LocalNormal, up);

            for (int n = 0; n < fVerts.Count; n++)
            {
                int     o     = (n + 1) % fVerts.Count;
                Vector3 delta = fVerts[n] - center;

                Vector2[] uv = new Vector2[2];
                for (int j = 0; j < 2; j++)
                {
                    uv[j].x = 0.5f + Vector3.Dot(delta, left);
                    uv[j].y = 0.5f + Vector3.Dot(delta, up);
                    delta    = fVerts[o] - center;
                }

                for (int j = 0; j < 2; j++)
                {
                    int sign = j == 0 ? -1 : 1;

                    BoneWeight[] bw = new BoneWeight[3];
                    if (hasBW) { bw[0] = fBW[n]; bw[1] = fBW[o]; bw[2] = centerWeight; }

                    data.Sides[j].AddTriangle(
                        new[] { fVerts[n], fVerts[o], center },
                        new[] { sign * data.Plane.LocalNormal, sign * data.Plane.LocalNormal, sign * data.Plane.LocalNormal },
                        new[] { uv[0], uv[1], new Vector2(0.5f, 0.5f) },
                        bw,
                        sign * data.Plane.LocalNormal,
                        data.Sides[j].SubIndices.Count - 1
                    );
                }
            }
        }

        static Vector3 GetCenter(List<Vector3> verts)
        {
            Vector3 c = Vector3.zero;
            foreach (var v in verts) c += v;
            return c / verts.Count;
        }

        static BoneWeight GetBoneWeightCenter(List<BoneWeight> weights)
        {
            var dict = new Dictionary<int, float>();
            foreach (var w in weights)
            {
                Accumulate(dict, w.boneIndex0, w.weight0);
                Accumulate(dict, w.boneIndex1, w.weight1);
                Accumulate(dict, w.boneIndex2, w.weight2);
                Accumulate(dict, w.boneIndex3, w.weight3);
            }

            var sorted = dict.OrderByDescending(kv => kv.Value).ToArray();
            int len    = Mathf.Min(sorted.Length, 4);
            float total = 0;
            for (int i = 0; i < len; i++) total += sorted[i].Value;

            BoneWeight center = new BoneWeight();
            if (len > 0) { center.boneIndex0 = sorted[0].Key; center.weight0 = sorted[0].Value / total; }
            if (len > 1) { center.boneIndex1 = sorted[1].Key; center.weight1 = sorted[1].Value / total; }
            if (len > 2) { center.boneIndex2 = sorted[2].Key; center.weight2 = sorted[2].Value / total; }
            if (len > 3) { center.boneIndex3 = sorted[3].Key; center.weight3 = sorted[3].Value / total; }
            return center;
        }

        static void Accumulate(Dictionary<int, float> dict, int key, float value)
        {
            if (dict.ContainsKey(key)) dict[key] += value;
            else dict[key] = value;
        }
    }
}
