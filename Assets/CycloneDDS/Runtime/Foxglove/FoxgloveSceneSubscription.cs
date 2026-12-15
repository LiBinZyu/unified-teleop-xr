using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace CycloneDDS.Foxglove
{
    internal sealed class FoxgloveSceneSubscription
    {
        private const int Capacity = 2048;
        private const int ModelCapacity = 128;
        private const int ModelBytesPerSnapshot = 16 * 1024 * 1024;
        private const int SnapshotIntervalMs = 33;
        private const int IdleIntervalMs = 100;
        private Frame _front = new();
        private Frame _mailbox = new();
        private Frame _back = new();
        private readonly NativeModel[] _models = new NativeModel[ModelCapacity];
        private Dictionary<ulong, ModelSource> _sources = new();
        private Dictionary<ulong, ModelSource> _nextSources = new();
        private readonly TaskCompletionSource<bool> _closed = new();
        private volatile bool _stop;
        internal volatile bool Receiving;
        internal volatile Exception Error;

        internal FoxgloveSceneSubscription(string topic, string transforms, string fixedFrame, string followFrame)
        {
            new Thread(() => Receive(topic, transforms, fixedFrame, followFrame))
            {
                IsBackground = true,
                Name = "Foxglove Scene snapshots"
            }.Start();
        }

        internal Task Stop()
        {
            _stop = true;
            return _closed.Task;
        }

        internal Frame Latest()
        {
            // Only the mailbox is shared. A failed exchange can wait for the next Unity frame.
            var ready = Volatile.Read(ref _mailbox);
            if (Volatile.Read(ref ready.Version) > _front.Version &&
                Interlocked.CompareExchange(ref _mailbox, _front, ready) == ready)
                _front = ready;
            return _front;
        }

        private void Receive(string topic, string transforms, string fixedFrame, string followFrame)
        {
            IntPtr scene = IntPtr.Zero;
            try
            {
                if (_stop) return;
                Check(cdds_scene_create(topic, transforms, fixedFrame, out scene), "Create");
                for (long version = 1; !_stop; ++version)
                {
                    _back.Count = cdds_scene_snapshot(scene, _back.Items, Capacity, out _back.Truncated, out int connected);
                    Check(_back.Count, "Snapshot");
                    if (connected != 0 || Receiving)
                    {
                        _back.HasFollowPose = connected != 0 && !string.IsNullOrEmpty(followFrame) &&
                            Check(cdds_scene_lookup_pose(scene, followFrame, out _back.FollowPose), "Resolve view frame") > 0;
                        _back.Received = System.Diagnostics.Stopwatch.GetTimestamp();
                        ReadModels(scene);
                        Volatile.Write(ref _back.Version, version);
                        _back = Interlocked.Exchange(ref _mailbox, _back);
                    }
                    Receiving = connected != 0;
                    Thread.Sleep(Receiving ? SnapshotIntervalMs : IdleIntervalMs);
                }
            }
            catch (Exception error) { Error = error; }
            finally
            {
                Receiving = false;
                try
                {
                    if (scene != IntPtr.Zero) cdds_scene_close(scene);
                }
                catch (Exception error) { Error ??= error; }
                finally { _closed.TrySetResult(true); }
            }
        }

        private void ReadModels(IntPtr scene)
        {
            int count = cdds_scene_models(scene, _models, ModelCapacity, out int truncated);
            Check(count, "Models");
            _back.Truncated |= truncated;
            int written = 0;
            int bytesLeft = ModelBytesPerSnapshot;
            _nextSources.Clear();
            for (int i = 0; i < count; ++i)
            {
                ref readonly var model = ref _models[i];
                if (!_nextSources.TryGetValue(model.AssetId, out var source))
                {
                    if (model.DataSize > bytesLeft)
                    {
                        _back.Truncated = 1;
                        continue;
                    }
                    bytesLeft -= model.DataSize;
                    if (!_sources.TryGetValue(model.AssetId, out source))
                    {
                        var data = model.DataSize == 0 ? Array.Empty<byte>() : new byte[model.DataSize];
                        if (data.Length != 0) Marshal.Copy(model.Data, data, 0, data.Length);
                        source = new ModelSource(model.AssetId, Marshal.PtrToStringUTF8(model.MediaType), data);
                    }
                    _nextSources.Add(model.AssetId, source);
                }
                _back.Models[written++] = new Model(model.Frame, model.Pose, model.Scale, model.Color,
                    model.OverrideColor != 0, source);
            }
            if (written < _back.ModelCount) Array.Clear(_back.Models, written, _back.ModelCount - written);
            _back.ModelCount = written;
            (_sources, _nextSources) = (_nextSources, _sources);
        }

        private static int Check(int result, string operation)
        {
            if (result < 0) throw new InvalidOperationException($"Foxglove Scene {operation} failed (DDS {result}).");
            return result;
        }

        internal sealed class Frame
        {
            internal readonly Primitive[] Items = new Primitive[Capacity];
            internal readonly Model[] Models = new Model[ModelCapacity];
            internal int Count, ModelCount, Truncated;
            internal long Version;
            internal long Received;
            internal RosPose FollowPose;
            internal bool HasFollowPose;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RosPose
        {
            private Vector3 _position;
            private Quaternion _rotation;

            internal void ToUnity(out Vector3 position, out Quaternion rotation)
            {
                UnityRosCoordinates.RosToUnity(_position.x, _position.y, _position.z,
                    _rotation.x, _rotation.y, _rotation.z, _rotation.w, out position, out rotation);
                rotation = Quaternion.Normalize(rotation);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Primitive
        {
            internal RosPose Frame, Pose;
            internal Vector3 Size;
            internal Color Color;
            internal float BottomScale, TopScale, ArrowOffset;
            internal Shape Shape;
        }

        internal enum Shape { Cube, Sphere, Cylinder, ArrowSegment }

        internal sealed class ModelSource
        {
            internal readonly ulong Id;
            internal readonly string MediaType;
            internal readonly byte[] Data;

            internal ModelSource(ulong id, string mediaType, byte[] data)
            {
                Id = id;
                MediaType = mediaType;
                Data = data;
            }
        }

        internal readonly struct Model
        {
            internal readonly RosPose Frame, Pose;
            internal readonly Vector3 Scale;
            internal readonly Color Color;
            internal readonly bool OverrideColor;
            internal readonly ModelSource Source;

            internal Model(RosPose frame, RosPose pose, Vector3 scale, Color color, bool overrideColor, ModelSource source)
            {
                Frame = frame;
                Pose = pose;
                Scale = scale;
                Color = color;
                OverrideColor = overrideColor;
                Source = source;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeModel
        {
            internal RosPose Frame, Pose;
            internal Vector3 Scale;
            internal Color Color;
            internal uint OverrideColor;
            internal ulong AssetId;
            internal IntPtr MediaType, Data;
            internal int DataSize;
        }

        [DllImport(CddsNative.LibName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int cdds_scene_create(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string sceneTopic,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string transformsTopic,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string fixedFrame,
            out IntPtr scene);

        [DllImport(CddsNative.LibName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int cdds_scene_snapshot(IntPtr scene, [Out] Primitive[] output, int capacity,
            out int truncated, out int connected);

        [DllImport(CddsNative.LibName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int cdds_scene_models(IntPtr scene, [Out] NativeModel[] output, int capacity, out int truncated);

        [DllImport(CddsNative.LibName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int cdds_scene_lookup_pose(IntPtr scene,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string source, out RosPose output);

        [DllImport(CddsNative.LibName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void cdds_scene_close(IntPtr scene);
    }
}
