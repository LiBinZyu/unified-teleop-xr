using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using Newtonsoft.Json.Linq;
using Color = UnityEngine.Color;
using UnityVector = UnityEngine.Vector3;

namespace CycloneDDS.Foxglove
{
    /// <summary>Decodes the static, uncompressed triangle meshes used by scene models.</summary>
    internal sealed class FoxgloveGltfMesh
    {
        private const uint GlbMagic = 0x46546C67, JsonChunk = 0x4E4F534A, BinaryChunk = 0x004E4942;
        private const int MaxVertices = 100_000, MaxIndices = 600_000;
        internal const int MaxFileBytes = 4 * 1024 * 1024;

        internal readonly struct Part
        {
            internal readonly int Start, Count;
            internal readonly Color Color;

            internal Part(int start, int count, Color color)
            {
                Start = start;
                Count = count;
                Color = color;
            }
        }

        internal readonly UnityVector[] Vertices, Normals;
        internal readonly int[] Indices;
        internal readonly Part[] Parts;

        private FoxgloveGltfMesh(Decoder decoder)
        {
            Vertices = decoder.Vertices.ToArray();
            Normals = decoder.Normals.ToArray();
            Indices = decoder.Indices.ToArray();
            Parts = decoder.Parts.ToArray();
        }

        internal static FoxgloveGltfMesh Decode(byte[] data, string mediaType)
        {
            if (data.Length == 0 || data.Length > MaxFileBytes) throw new InvalidDataException("Invalid glTF file size.");
            var input = data.AsSpan();
            bool binary = input.Length >= 12 && ReadUInt(input, 0) == GlbMagic;
            if (!binary || !string.Equals(mediaType, "model/gltf-binary", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException($"Unsupported model media type '{mediaType}'.");

            if (ReadUInt(input, 4) != 2 || ReadUInt(input, 8) != data.Length ||
                input.Length < 20 || ReadUInt(input, 16) != JsonChunk)
                throw new InvalidDataException("Invalid GLB 2.0 header.");
            int jsonLength = checked((int)ReadUInt(input, 12));
            var json = input.Slice(20, jsonLength);
            int next = 20 + jsonLength;
            if (next > input.Length - 8 || ReadUInt(input, next + 4) != BinaryChunk)
                throw new InvalidDataException("Missing GLB binary buffer.");
            var bin = new ArraySegment<byte>(data, next + 8, checked((int)ReadUInt(input, next)));

            var document = JObject.Parse(Encoding.UTF8.GetString(json));
            if ((string)document["asset"]?["version"] != "2.0" ||
                document["extensionsRequired"] is JArray required && required.Count > 0)
                throw new NotSupportedException("Expected glTF 2.0 without required extensions.");
            if (document["textures"] is JArray textures && textures.Count > 0)
                throw new NotSupportedException("Model textures are unsupported.");
            return new FoxgloveGltfMesh(new Decoder(document, bin));
        }

        private static uint ReadUInt(ReadOnlySpan<byte> bytes, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset));

        private sealed class Decoder
        {
            private readonly JObject _doc;
            private readonly ArraySegment<byte> _buffer;
            private readonly bool[] _visited;
            internal readonly List<UnityVector> Vertices = new(), Normals = new();
            internal readonly List<int> Indices = new();
            internal readonly List<Part> Parts = new();

            internal Decoder(JObject document, ArraySegment<byte> bin)
            {
                _doc = document;
                var buffers = (JArray)_doc["buffers"];
                if (buffers.Count != 1 || buffers[0]["uri"] != null || bin.Count < (int)buffers[0]["byteLength"])
                    throw new InvalidDataException("Expected a single embedded GLB buffer.");
                _buffer = bin;

                _visited = new bool[((JArray)_doc["nodes"]).Count];
                var scene = _doc["scenes"][(int?)_doc["scene"] ?? 0];
                foreach (int node in (JArray)scene["nodes"])
                    ReadNode(node, Matrix4x4.Identity, 0);
                if (Parts.Count == 0) throw new InvalidDataException("The model has no triangle meshes.");
            }

            private void ReadNode(int index, Matrix4x4 parent, int depth)
            {
                if (depth > 64 || (uint)index >= (uint)_visited.Length || _visited[index])
                    throw new InvalidDataException("Invalid glTF node hierarchy.");
                _visited[index] = true;
                var node = _doc["nodes"][index];
                var local = node["matrix"] is JArray matrix ? ReadMatrix(matrix) : ReadTransform(node);
                var world = local * parent;
                if (node["skin"] != null) throw new NotSupportedException("Skinned meshes are unsupported.");
                if (node["mesh"] != null)
                    foreach (var primitive in (JArray)_doc["meshes"][(int)node["mesh"]]["primitives"])
                        ReadPrimitive(primitive, world);
                if (node["children"] is JArray children)
                    foreach (int child in children) ReadNode(child, world, depth + 1);
            }

            private void ReadPrimitive(JToken primitive, Matrix4x4 transform)
            {
                if (((int?)primitive["mode"] ?? 4) != 4 || primitive["targets"] != null)
                    throw new NotSupportedException("Expected static glTF triangles.");
                var attributes = primitive["attributes"];
                var positions = Access((int)attributes["POSITION"], "VEC3", 5126);
                if (attributes["NORMAL"] == null) throw new NotSupportedException("GLB triangle meshes require vertex normals.");
                var normals = Access((int)attributes["NORMAL"], "VEC3", 5126);
                var indices = primitive["indices"] != null ? Access((int)primitive["indices"], "SCALAR") : default;
                int indexCount = indices.Count == 0 ? positions.Count : indices.Count;
                if (indexCount % 3 != 0 || Vertices.Count + positions.Count > MaxVertices ||
                    Indices.Count + indexCount > MaxIndices || Parts.Count >= 128 ||
                    normals.Count != positions.Count || !Matrix4x4.Invert(transform, out var inverse))
                    throw new InvalidDataException("Invalid or oversized glTF triangle geometry.");

                int vertexStart = Vertices.Count;
                int indexStart = Indices.Count;
                var normalTransform = Matrix4x4.Transpose(inverse);
                for (int i = 0; i < positions.Count; ++i)
                {
                    Vertices.Add(ToUnity(Vector3.Transform(positions.Vector(i), transform)));
                    Normals.Add(ToUnity(Vector3.Normalize(Vector3.TransformNormal(normals.Vector(i), normalTransform))));
                }
                bool flip = transform.GetDeterminant() > 0;
                for (int i = 0; i < indexCount; i += 3)
                {
                    int a = VertexIndex(indices, i, positions.Count) + vertexStart;
                    int b = VertexIndex(indices, i + (flip ? 2 : 1), positions.Count) + vertexStart;
                    int c = VertexIndex(indices, i + (flip ? 1 : 2), positions.Count) + vertexStart;
                    Indices.Add(a);
                    Indices.Add(b);
                    Indices.Add(c);
                }
                var color = primitive["material"] != null
                    ? _doc["materials"][(int)primitive["material"]]["pbrMetallicRoughness"]?["baseColorFactor"]
                    : null;
                Parts.Add(new Part(indexStart, indexCount, color == null ? Color.white :
                    new Color((float)color[0], (float)color[1], (float)color[2], (float)color[3])));
            }

            private Accessor Access(int index, string type, int requiredComponent = 0)
            {
                var accessor = _doc["accessors"][index];
                var view = _doc["bufferViews"][(int)accessor["bufferView"]];
                if ((int)view["buffer"] != 0) throw new InvalidDataException("Invalid GLB buffer index.");
                int component = (int)accessor["componentType"];
                int count = (int)accessor["count"];
                int size = requiredComponent == 5126 && component == 5126 ? 12 : component switch
                {
                    5121 => 1,
                    5123 => 2,
                    5125 => 4,
                    _ => 0
                };
                int viewOffset = (int?)view["byteOffset"] ?? 0;
                int viewLength = (int)view["byteLength"];
                int offset = (int?)accessor["byteOffset"] ?? 0;
                int stride = (int?)view["byteStride"] ?? size;
                if ((string)accessor["type"] != type || accessor["sparse"] != null || size == 0 ||
                    requiredComponent != 0 && component != requiredComponent || count <= 0 ||
                    viewOffset < 0 || viewLength < 0 || (long)viewOffset + viewLength > _buffer.Count ||
                    stride < size || offset < 0 || offset + (long)(count - 1) * stride + size > viewLength)
                    throw new InvalidDataException("Invalid glTF accessor.");
                return new Accessor(_buffer.Array, _buffer.Offset + viewOffset + offset, stride, component, count);
            }
        }

        private readonly struct Accessor
        {
            private readonly byte[] _buffer;
            private readonly int _offset, _stride, _component;
            internal readonly int Count;

            internal Accessor(byte[] buffer, int offset, int stride, int component, int count)
            {
                _buffer = buffer;
                _offset = offset;
                _stride = stride;
                _component = component;
                Count = count;
            }

            internal Vector3 Vector(int index)
            {
                var bytes = _buffer.AsSpan(_offset + index * _stride);
                return new Vector3(BitConverter.Int32BitsToSingle((int)ReadUInt(bytes, 0)),
                    BitConverter.Int32BitsToSingle((int)ReadUInt(bytes, 4)),
                    BitConverter.Int32BitsToSingle((int)ReadUInt(bytes, 8)));
            }

            internal int Index(int index)
            {
                var bytes = _buffer.AsSpan(_offset + index * _stride);
                return _component switch
                {
                    5121 => bytes[0],
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                    _ => checked((int)ReadUInt(bytes, 0))
                };
            }
        }

        private static int VertexIndex(Accessor accessor, int i, int vertexCount)
        {
            int index = accessor.Count == 0 ? i : accessor.Index(i);
            if ((uint)index >= (uint)vertexCount) throw new InvalidDataException("glTF index is out of bounds.");
            return index;
        }

        private static Matrix4x4 ReadMatrix(JArray m) => new(
            (float)m[0], (float)m[1], (float)m[2], (float)m[3],
            (float)m[4], (float)m[5], (float)m[6], (float)m[7],
            (float)m[8], (float)m[9], (float)m[10], (float)m[11],
            (float)m[12], (float)m[13], (float)m[14], (float)m[15]);

        private static Matrix4x4 ReadTransform(JToken node)
        {
            var scale = node["scale"];
            var rotation = node["rotation"];
            var translation = node["translation"];
            return Matrix4x4.CreateScale(scale == null ? Vector3.One : new Vector3((float)scale[0], (float)scale[1], (float)scale[2])) *
                Matrix4x4.CreateFromQuaternion(rotation == null ? Quaternion.Identity :
                    new Quaternion((float)rotation[0], (float)rotation[1], (float)rotation[2], (float)rotation[3])) *
                Matrix4x4.CreateTranslation(translation == null ? Vector3.Zero :
                    new Vector3((float)translation[0], (float)translation[1], (float)translation[2]));
        }

        // glTF Y-up to Foxglove Z-up, then ROS coordinates to Unity.
        private static UnityVector ToUnity(Vector3 vector)
        {
            if (!float.IsFinite(vector.X) || !float.IsFinite(vector.Y) || !float.IsFinite(vector.Z))
                throw new InvalidDataException("Non-finite glTF vertex or normal.");
            return new UnityVector(vector.Z, vector.Y, vector.X);
        }
    }
}
