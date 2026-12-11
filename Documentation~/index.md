# Mesh Cut System

[![Unity 6](https://img.shields.io/badge/Unity-6000.0-000000?logo=unity&logoColor=white)](https://unity.com/releases/editor/archive)
[![UPM](https://img.shields.io/badge/UPM-com.ram.mesh--cut--system-2563eb)](package.json)
[![License: MIT](https://img.shields.io/badge/License-MIT-22c55e.svg)](LICENSE.md)
[![GitHub release](https://img.shields.io/github/v/release/ramalingamthangamani/unity-mesh-cut-system?label=release)](https://github.com/ramalingamthangamani/unity-mesh-cut-system/releases)

> **Mesh Cut System** — async planar mesh cutting and connected-component fragment separation for Unity 6.

Async planar mesh cutting and connected-component fragment separation for **Unity 6**.

Zero external dependencies (`UnityEngine` + `System` only).

## Install

Package Manager ▸ **Add package from git URL** (or **Add package from disk…** pointing at `package.json`), or add to `Packages/manifest.json`:

```json
"com.ram.mesh-cut-system": "https://github.com/ramalingamthangamani/unity-mesh-cut-system.git#v1.0.0"
```

## Main Types

- `MeshCutter` / `AsyncCutWorker` — planar triangle clipping, cap generation, and background worker cutting.
- `MeshSeparator` / `FragmentSeparation` — connected-component splitting and fragment separation physics/profiles.
- `CutterBase`, `CutRegion`, `CutTargetRegistry` — plane-based cutter and cut-region tracking.

---

## Requirements

- Unity **6000.0** (Unity 6) or newer
- No external packages - `UnityEngine` and `System` only

## Documentation

- [Documentation~/index.md](Documentation~/index.md) - full package guide
- [CHANGELOG.md](CHANGELOG.md) - release history
- [LICENSE.md](LICENSE.md) - MIT license

## Contributing

Issues and pull requests are welcome. For larger changes, please open an issue first so the approach can be discussed.

## Contributors

Built and maintained with:

- [Charan B](https://github.com/Charanbtech)
- [Prabakaran R](https://github.com/praba-gits)
- [Surya](https://github.com/Surya507)

## License

MIT License — Copyright (c) 2026 VR Knee Surgery. See [LICENSE.md](LICENSE.md).
