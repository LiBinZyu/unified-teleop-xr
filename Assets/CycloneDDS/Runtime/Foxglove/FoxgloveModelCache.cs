using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using ModelSource = CycloneDDS.Foxglove.FoxgloveSceneSubscription.ModelSource;

namespace CycloneDDS.Foxglove
{
    /// <summary>Imports model geometry off-thread and owns the corresponding Unity meshes.</summary>
    internal sealed class FoxgloveModelCache : IDisposable
    {
        private const int MaxEntries = 128, MaxPending = 2, MaxMeshBytes = 48 * 1024 * 1024;
        private readonly Dictionary<ulong, Entry> _entries = new();
        private readonly List<ulong> _abandoned = new();
        private long _frame;
        private int _meshBytes, _pending;
        private bool _uploaded;

        internal sealed class Entry
        {
            internal Mesh Mesh;
            internal Bounds Bounds;
            internal FoxgloveGltfMesh.Part[] Parts;
            internal Task<(FoxgloveGltfMesh Data, string Error)> Load;
            internal long LastUsed;
            internal int Bytes;
        }

        internal void BeginFrame(FoxgloveSceneSubscription.Frame frame)
        {
            ++_frame;
            _uploaded = false;
            for (int i = 0; i < frame.ModelCount; ++i)
                if (_entries.TryGetValue(frame.Models[i].Source.Id, out var entry)) entry.LastUsed = _frame;

            _abandoned.Clear();
            _pending = 0;
            foreach (var (key, entry) in _entries)
            {
                if (entry.Load == null) continue;
                if (entry.Load.IsCompleted && entry.LastUsed != _frame) _abandoned.Add(key);
                else ++_pending;
            }
            foreach (ulong id in _abandoned) _entries.Remove(id);
        }

        internal Entry FindOrLoad(ModelSource source)
        {
            if (!_entries.TryGetValue(source.Id, out var entry))
            {
                if (_pending >= MaxPending || _entries.Count == MaxEntries && !EvictUnused()) return null;
                _entries.Add(source.Id, new Entry { LastUsed = _frame, Load = Task.Run(() => Load(source)) });
                ++_pending;
                return null;
            }
            if (!_uploaded && entry.Load?.IsCompleted == true)
            {
                var (data, error) = entry.Load.GetAwaiter().GetResult();
                entry.Load = null;
                --_pending;
                if (data != null)
                {
                    int bytes = data.Vertices.Length * 24 + data.Indices.Length * sizeof(int);
                    while (_meshBytes + bytes > MaxMeshBytes && EvictUnused()) { }
                    if (_meshBytes + bytes <= MaxMeshBytes)
                    {
                        Upload(entry, data, bytes);
                        _uploaded = true;
                    }
                    else error = "Mesh cache capacity exceeded.";
                }
                if (error != null) Debug.LogError($"Foxglove model {source.Id:x}: {error}");
            }
            return entry.Mesh != null ? entry : null;
        }

        private void Upload(Entry entry, FoxgloveGltfMesh data, int bytes)
        {
            var mesh = new Mesh
            {
                name = "Foxglove Model",
                indexFormat = data.Vertices.Length > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16,
                vertices = data.Vertices,
                normals = data.Normals,
                subMeshCount = data.Parts.Length
            };
            for (int i = 0; i < data.Parts.Length; ++i)
            {
                var part = data.Parts[i];
                mesh.SetIndices(data.Indices, part.Start, part.Count, MeshTopology.Triangles, i, false);
                data.Parts[i] = new FoxgloveGltfMesh.Part(part.Start, part.Count, part.Color.gamma);
            }
            mesh.RecalculateBounds();
            entry.Bounds = mesh.bounds;
            mesh.UploadMeshData(true);
            entry.Mesh = mesh;
            entry.Parts = data.Parts;
            entry.Bytes = bytes;
            _meshBytes += bytes;
        }

        private bool EvictUnused()
        {
            Entry oldest = null;
            ulong id = 0;
            foreach (var pair in _entries)
            {
                var candidate = pair.Value;
                if (candidate.Load != null || candidate.LastUsed == _frame ||
                    oldest != null && candidate.LastUsed >= oldest.LastUsed) continue;
                oldest = candidate;
                id = pair.Key;
            }
            if (oldest == null) return false;
            if (oldest.Mesh != null) UnityEngine.Object.Destroy(oldest.Mesh);
            _meshBytes -= oldest.Bytes;
            return _entries.Remove(id);
        }

        private static (FoxgloveGltfMesh, string) Load(ModelSource source)
        {
            try
            {
                if (source.Data.Length == 0)
                    throw new InvalidDataException("Expected embedded ModelPrimitive.data.");
                return (FoxgloveGltfMesh.Decode(source.Data, source.MediaType), null);
            }
            catch (Exception error) { return (null, error.Message); }
        }

        public void Dispose()
        {
            foreach (var entry in _entries.Values)
                if (entry.Mesh != null) UnityEngine.Object.Destroy(entry.Mesh);
            _entries.Clear();
        }
    }
}
