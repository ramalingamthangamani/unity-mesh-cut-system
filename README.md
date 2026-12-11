# Mesh Cut System

Async planar mesh cutting and connected-component fragment separation for **Unity 6**.

Zero external dependencies (`UnityEngine` + `System` only).

## Install

Package Manager ▸ **Add package from git URL** (or **Add package from disk…** pointing at `package.json`), or add to `Packages/manifest.json`:

```json
"com.ram.mesh-cut-system": "https://github.com/ramalingamthangamani/Mesh-Cut-System.git#v1.0.0"
```

## Main Types

- `MeshCutter` / `AsyncCutWorker` — planar triangle clipping, cap generation, and background worker cutting.
- `MeshSeparator` / `FragmentSeparation` — connected-component splitting and fragment separation physics/profiles.
- `CutterBase`, `CutRegion`, `CutTargetRegistry` — plane-based cutter and cut-region tracking.
