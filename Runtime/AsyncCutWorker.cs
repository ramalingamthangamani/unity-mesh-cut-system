using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace MeshCutSystem
{
    public class AsyncCutWorker
    {
        public OnCutDelegate OnCut;

        private readonly AutoResetEvent    _signal  = new AutoResetEvent(false);
        private readonly Queue<CutInfo>    _queue   = new Queue<CutInfo>();
        private readonly MeshCutter        _cutter  = new MeshCutter();
        private          Thread[]          _pool;

        // Owner-controlled shutdown flag. The worker threads themselves never touch Unity
        // objects to decide their lifetime (Unity Object comparisons are main-thread API);
        // the owning CutterBase calls Stop() from the main thread instead.
        private volatile bool _stopped;

        public AsyncCutWorker(CutterBase behaviour)
        {
            // One thread is enough: resections are seconds apart and MeshCutter runs a
            // single job per cut. (A per-core pool per cutter just leaks idle threads.)
            const int threads = 1;
            _pool = new Thread[threads];
            for (int i = 0; i < threads; i++)
            {
                _pool[i] = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name         = "MeshCutWorker_" + i
                };
                _pool[i].Start();
            }
        }

        public void Enqueue(CutInfo info)
        {
            lock (_queue) _queue.Enqueue(info);
            _signal.Set();
        }

        /// <summary>
        /// Shut the worker threads down. Idle threads are parked in WaitOne with no timeout,
        /// so one Set per thread wakes each in turn to observe the flag and exit.
        /// </summary>
        public void Stop()
        {
            _stopped = true;
            for (int i = 0; i < _pool.Length; i++) _signal.Set();
        }

        void WorkerLoop()
        {
            while (!_stopped && !CutterBase.ApplicationHasQuit)
            {
                if (_queue.Count == 0) { _signal.WaitOne(); continue; }

                CutInfo info = null;
                lock (_queue) { if (_queue.Count > 0) info = _queue.Dequeue(); }
                if (info == null) continue;

                try
                {
                    CutVirtualMesh[] result = _cutter.Cut(ref info);
                    info.CreatedMeshes = result;
                    OnCut?.Invoke(result != null, info);
                }
                catch (Exception e)
                {
                    OnCut?.Invoke(false, info);
                    Debug.LogError("MeshCutSystem: Async cut failed. " + e);
                }
            }
            Debug.Log("MeshCutSystem: Worker thread finished.");
        }
    }
}
