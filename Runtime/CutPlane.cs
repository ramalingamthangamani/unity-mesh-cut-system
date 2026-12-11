using UnityEngine;

namespace MeshCutSystem
{
    public class CutPlane
    {
        public Vector3 LocalPosition { get; }
        public Vector3 LocalNormal   { get; }
        public Vector3 WorldPosition { get; }
        public Vector3 WorldNormal   { get; }

        public CutPlane(Vector3 localPosition, Vector3 localNormal, Vector3 worldPosition, Vector3 worldNormal)
        {
            LocalPosition = localPosition;
            LocalNormal   = localNormal.normalized;
            WorldPosition = worldPosition;
            WorldNormal   = worldNormal;
        }

        public int GetSide(Vector3 point)
        {
            Vector3 delta = (point - LocalPosition).normalized;
            return Vector3.Dot(LocalNormal, delta) <= 0 ? 1 : 0;
        }

        public void Raycast(Ray ray, out float distance)
        {
            float   dot = Vector3.Dot(LocalNormal, LocalPosition);
            Vector3 hit = ray.origin + ((dot - Vector3.Dot(LocalNormal, ray.origin)) / Vector3.Dot(LocalNormal, ray.direction)) * ray.direction;
            distance = Vector3.Distance(hit, ray.origin);
        }
    }
}
