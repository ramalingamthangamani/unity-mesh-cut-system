using System.Collections.Generic;

namespace MeshCutSystem
{
    public static class CutTargetRegistry
    {
        public static List<SurgicalMeshTarget> Targets = new List<SurgicalMeshTarget>();

        public static void Register(SurgicalMeshTarget target)
        {
            if (!Targets.Contains(target))
                Targets.Add(target);
        }

        public static void Unregister(SurgicalMeshTarget target)
        {
            Targets.Remove(target);
        }
    }
}
