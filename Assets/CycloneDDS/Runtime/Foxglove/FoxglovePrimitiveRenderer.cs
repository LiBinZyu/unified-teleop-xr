using System;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using Shape = CycloneDDS.Foxglove.FoxgloveSceneSubscription.Shape;

namespace CycloneDDS.Foxglove
{
    internal sealed class FoxglovePrimitiveRenderer : IDisposable
    {
        private static readonly ProfilerMarker DrawMarker = new("Foxglove Scene.Render");
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int SceneColor = Shader.PropertyToID("_SceneColor");
        private static readonly int EndScales = Shader.PropertyToID("_EndScales");
        private static readonly Quaternion ArrowRotation = Quaternion.Euler(90f, 0f, 0f);

        private readonly Mesh _cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        private readonly Mesh _sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
        private readonly Mesh _cylinder = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");
        private readonly MaterialPropertyBlock _properties = new();
        private readonly FoxgloveModelCache _models = new();
        private readonly Material _primitiveMaterial;
        private readonly Material _transparentModelMaterial;
        private readonly MaterialPropertyBlock _modelProperties = new();
        private RenderParams _parameters;
        private RenderParams _modelOpaque, _modelTransparent;

        internal FoxglovePrimitiveRenderer(Shader primitiveShader, Material modelMaterial)
        {
            _primitiveMaterial = new Material(primitiveShader) { renderQueue = (int)RenderQueue.Geometry };
            _parameters = new RenderParams(_primitiveMaterial)
            {
                matProps = _properties,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off
            };
            _modelOpaque = _parameters;
            _modelOpaque.material = modelMaterial;
            _modelOpaque.matProps = _modelProperties;
            _transparentModelMaterial = new Material(modelMaterial) { renderQueue = (int)RenderQueue.Transparent };
            _transparentModelMaterial.SetOverrideTag("RenderType", "Transparent");
            _transparentModelMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _transparentModelMaterial.SetFloat("_Surface", 1);
            _transparentModelMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            _transparentModelMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            _transparentModelMaterial.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            _transparentModelMaterial.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            _transparentModelMaterial.SetFloat("_ZWrite", 0);
            _modelTransparent = _modelOpaque;
            _modelTransparent.material = _transparentModelMaterial;
        }

        internal int Draw(Transform root, FoxgloveSceneSubscription.Frame frame, bool measure, out Bounds? bounds)
        {
            using var marker = DrawMarker.Auto();
            bounds = null;
            _parameters.layer = _modelOpaque.layer = _modelTransparent.layer = root.gameObject.layer;
            var origin = root.localToWorldMatrix;
            int drawn = 0;
            for (int i = 0; i < frame.Count; ++i)
            {
                ref readonly var primitive = ref frame.Items[i];
                var size = new Vector3(primitive.Size.y, primitive.Size.z, primitive.Size.x);
                var mesh = primitive.Shape switch
                {
                    Shape.Cube => _cube,
                    Shape.Sphere => _sphere,
                    _ => _cylinder
                };
                primitive.Frame.ToUnity(out var parentPosition, out var parentRotation);
                primitive.Pose.ToUnity(out var position, out var rotation);
                if (primitive.Shape == Shape.ArrowSegment)
                {
                    position += rotation * (Vector3.forward * primitive.ArrowOffset);
                    rotation *= ArrowRotation;
                }
                bool cylinder = mesh == _cylinder;
                if (cylinder) size.y *= 0.5f; // Unity's cylinder mesh is two units tall.
                if (!(size.x > 0 && size.y > 0 && size.z > 0 && primitive.Color.a > 0)) continue;

                position = parentPosition + parentRotation * position;
                var local = Matrix4x4.TRS(position, parentRotation * rotation, size);
                var world = origin * local;
                float diameter = Mathf.Max(1f, Mathf.Max(primitive.BottomScale, primitive.TopScale));
                var dimensions = new Vector3(diameter, cylinder ? 2f : 1f, diameter);
                _parameters.worldBounds = GetWorldBounds(world, Vector3.zero, dimensions);
                if (measure) IncludeBounds(ref bounds, GetWorldBounds(local, Vector3.zero, dimensions));
                _properties.SetColor(SceneColor, primitive.Color);
                _properties.SetVector(EndScales, new Vector4(primitive.BottomScale, primitive.TopScale, 0, 0));
                Graphics.RenderMesh(_parameters, mesh, 0, world);
                ++drawn;
            }
            return drawn + DrawModels(origin, frame, measure, ref bounds);
        }

        internal void DrawGoal(Transform root, Vector3 position, Quaternion? heading)
        {
            _properties.SetVector(EndScales, new Vector4(1, 1, 0, 0));
            _properties.SetColor(SceneColor, new Color(.25f, .9f, .75f, 1f));
            var origin = root.localToWorldMatrix * Matrix4x4.TRS(position + Vector3.up * .025f,
                heading.GetValueOrDefault(Quaternion.identity), Vector3.one);
            if (!heading.HasValue)
            {
                var marker = origin * Matrix4x4.Scale(new Vector3(.09f, .04f, .09f));
                _parameters.worldBounds = GetWorldBounds(marker, Vector3.zero, Vector3.one);
                Graphics.RenderMesh(_parameters, _sphere, 0, marker);
                return;
            }
            DrawGoalPart(origin, new Vector3(0, 0, .12f), 0, new Vector3(.035f, .04f, .30f));
            DrawGoalPart(origin, new Vector3(-.05f, 0, .24f), 45, new Vector3(.035f, .04f, .15f));
            DrawGoalPart(origin, new Vector3(.05f, 0, .24f), -45, new Vector3(.035f, .04f, .15f));
        }

        private void DrawGoalPart(Matrix4x4 origin, Vector3 position, float yaw, Vector3 scale)
        {
            var matrix = origin * Matrix4x4.TRS(position, Quaternion.Euler(0, yaw, 0), scale);
            _parameters.worldBounds = GetWorldBounds(matrix, Vector3.zero, Vector3.one);
            Graphics.RenderMesh(_parameters, _cube, 0, matrix);
        }

        private int DrawModels(Matrix4x4 origin, FoxgloveSceneSubscription.Frame frame, bool measure, ref Bounds? bounds)
        {
            _models.BeginFrame(frame);
            int drawn = 0;
            for (int i = 0; i < frame.ModelCount; ++i)
            {
                ref readonly var model = ref frame.Models[i];
                if (model.OverrideColor && model.Color.a <= 0) continue;
                var asset = _models.FindOrLoad(model.Source);
                if (asset == null) continue;
                model.Frame.ToUnity(out var parentPosition, out var parentRotation);
                model.Pose.ToUnity(out var position, out var rotation);
                var scale = new Vector3(model.Scale.y, model.Scale.z, model.Scale.x);
                var local = Matrix4x4.TRS(parentPosition + parentRotation * position, parentRotation * rotation, scale);
                var world = origin * local;
                var box = asset.Bounds;
                _modelOpaque.worldBounds = _modelTransparent.worldBounds = GetWorldBounds(world, box.center, box.size);
                bool visible = false;
                for (int part = 0; part < asset.Parts.Length; ++part)
                {
                    var color = model.OverrideColor ? model.Color : asset.Parts[part].Color;
                    if (color.a <= 0) continue;
                    visible = true;
                    _modelProperties.SetColor(BaseColor, color);
                    Graphics.RenderMesh(color.a < 1f ? _modelTransparent : _modelOpaque, asset.Mesh, part, world);
                }
                if (measure && visible) IncludeBounds(ref bounds, GetWorldBounds(local, box.center, box.size));
                ++drawn;
            }
            return drawn;
        }

        private static void IncludeBounds(ref Bounds? bounds, Bounds item)
        {
            if (!float.IsFinite(item.center.sqrMagnitude) || !float.IsFinite(item.size.sqrMagnitude)) return;
            if (bounds is Bounds aggregate)
            {
                aggregate.Encapsulate(item);
                bounds = aggregate;
            }
            else bounds = item;
        }

        private static Bounds GetWorldBounds(in Matrix4x4 world, Vector3 center, Vector3 dimensions)
        {
            var size = new Vector3(
                dimensions.x * Mathf.Abs(world.m00) + dimensions.y * Mathf.Abs(world.m01) + dimensions.z * Mathf.Abs(world.m02),
                dimensions.x * Mathf.Abs(world.m10) + dimensions.y * Mathf.Abs(world.m11) + dimensions.z * Mathf.Abs(world.m12),
                dimensions.x * Mathf.Abs(world.m20) + dimensions.y * Mathf.Abs(world.m21) + dimensions.z * Mathf.Abs(world.m22));
            return new Bounds(world.MultiplyPoint3x4(center), size);
        }

        public void Dispose()
        {
            _models.Dispose();
            UnityEngine.Object.Destroy(_primitiveMaterial);
            UnityEngine.Object.Destroy(_transparentModelMaterial);
        }
    }
}
