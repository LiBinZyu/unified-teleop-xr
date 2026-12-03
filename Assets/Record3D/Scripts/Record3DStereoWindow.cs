using System;
using System.Runtime.CompilerServices;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Serialization;
using Object = UnityEngine.Object;

[assembly: InternalsVisibleTo("Record3D.Tests")]

namespace Record3D
{
    public enum Record3DStereoFlow
    {
        [InspectorName("Backward Warp")] BackwardWarp,
        [InspectorName("RowFlowV2")] RowFlowV2,
        [InspectorName("RowFlowV3Sym")] RowFlowV3Sym
    }

    [Serializable]
    public struct Record3DStereoWindowSettings
    {
        public const float MinimumDistanceMeters = 1f;
        public const float MaximumDistanceMeters = 3f;

        public Camera viewer;
        public bool forceMonoVideo;
        public Record3DStereoFlow flow;
        [SerializeField, HideInInspector, FormerlySerializedAs("useRowFlowV2")]
        private bool _legacyUseRowFlowV2;
        [Range(MinimumDistanceMeters, MaximumDistanceMeters)] public float distanceMeters;

        public static Record3DStereoWindowSettings Default => new()
        {
            distanceMeters = 1.20f
        };

        internal void MigrateLegacyFlow()
        {
            if (_legacyUseRowFlowV2 && flow == Record3DStereoFlow.BackwardWarp)
                flow = Record3DStereoFlow.RowFlowV2;
            _legacyUseRowFlowV2 = false;
        }
    }

    internal sealed class Record3DStereoWindow : IDisposable
    {
        private static readonly uint[] NoDepth = { 0 };
        private const int RowWidth = 256;
        private const int RowHeight = 192;

        private readonly ComputeShader _warp = Resources.Load<ComputeShader>("Record3DBackwardWarp");
        private readonly Material _material = Resources.Load<Material>("Record3DStereoWindow");
        private readonly MaterialPropertyBlock _display = new();
        private readonly CommandBuffer _commands = new() { name = "Record3D Stereo Video" };
        private readonly int[] _size = new int[4];
        private readonly int[] _depthSize = new int[2];
        private readonly int _preprocess;
        private readonly int _sample;
        private readonly int _prepareRowFlow;
        private readonly int _composeRowFlow;
        private GraphicsBuffer _hasDepth;
        private RenderTexture _flow;
        private RenderTexture _stereo;
        private RenderTexture _rowFlow;
        private Tensor<float> _rowInput;
        private Worker _rowWorker;
        private Record3DStereoFlow _failedFlow;
        private Record3DStereoFlow _workerFlow;
        private Record3DStereoFlow _lastFlow;
        private uint _lastFrame = uint.MaxValue;
        private bool _lastStereo;
        private bool _lastFlipY;
        private int _lastImageRotation;
        private Vector3Int _failedSize;

        internal RenderTexture StereoTexture => _stereo;
        internal RenderTexture FlowTexture => _flow;
        internal RenderTexture RowFlowTexture => _lastFlow != Record3DStereoFlow.BackwardWarp ? _rowFlow : null;
        internal Record3DStereoFlow ActiveFlow => _lastFlow;

        internal Record3DStereoWindow()
        {
            if (_warp == null || _material == null || !_material.shader.isSupported)
            {
                Record3DLogger.GPU("Stereo Window Backward Warp assets are unavailable.", Record3DLogLevel.Error);
                return;
            }

            _preprocess = _warp.FindKernel("PreprocessFlow");
            _sample = _warp.FindKernel("SampleStereo");
            _prepareRowFlow = _warp.FindKernel("PrepareRowFlow");
            _composeRowFlow = _warp.FindKernel("ComposeRowFlow");
        }

        internal int Render(IRecord3DGpuProcessor processor, Record3DStereoWindowSettings settings, Transform origin,
            int imageRotation = 0, float reconstructionScale = 1f)
        {
            Camera viewer = settings.viewer != null ? settings.viewer : Camera.main;
            if (_warp == null || _material == null || !_material.shader.isSupported || viewer == null ||
                processor.RgbRingArray == null || processor.DepthRingArray == null)
                return 0;

            int width = processor.CurrentRgbWidth;
            int height = processor.CurrentRgbHeight;
            float distance = Mathf.Clamp(settings.distanceMeters, Record3DStereoWindowSettings.MinimumDistanceMeters,
                Record3DStereoWindowSettings.MaximumDistanceMeters);
            if (!TryGetAperture(processor.CurrentUnprojection, width, height, reconstructionScale, out Rect aperture))
                return 0;
            if (!EnsureTargets(width, height, processor.CurrentDepthStride)) return 0;

            imageRotation = Mathf.Clamp(imageRotation, 0, 3);
            bool stereo = !settings.forceMonoVideo;
            Quaternion roll = Record3DRenderer.GetImageRotation(imageRotation);
            var flow = stereo && settings.flow != _failedFlow ? settings.flow : Record3DStereoFlow.BackwardWarp;
            if (_lastFrame != processor.ProcessedFrameCount || _lastStereo != stereo || _lastFlow != flow ||
                _lastFlipY != processor.FlipY || _lastImageRotation != imageRotation)
            {
                try
                {
                    UpdateVideo(processor, stereo, flow, imageRotation);
                }
                catch (Exception ex) when (flow != Record3DStereoFlow.BackwardWarp)
                {
                    _commands.Clear();
                    ReleaseRowFlow();
                    _failedFlow = flow;
                    Record3DLogger.GPU($"{flow} unavailable, using Backward Warp: {ex.Message}", Record3DLogLevel.Warning);
                    UpdateVideo(processor, stereo, Record3DStereoFlow.BackwardWarp, imageRotation);
                }
            }

            Matrix4x4 apertureToWorld = (origin != null ? origin.localToWorldMatrix : Matrix4x4.identity) * Matrix4x4.Rotate(roll);
            Vector3 center = apertureToWorld.MultiplyPoint3x4(aperture.center) +
                (origin != null ? origin.forward : Vector3.forward) * distance;
            apertureToWorld.SetColumn(3, new Vector4(center.x, center.y, center.z, 1));
            Vector2 size = aperture.size;
            float diameter = apertureToWorld.MultiplyVector(Vector3.right * size.x).magnitude +
                apertureToWorld.MultiplyVector(Vector3.up * size.y).magnitude;
            _display.SetTexture("_VideoTex", _stereo);
            _display.SetMatrix("_ApertureToWorld", apertureToWorld);
            _display.SetVector("_ApertureSize", size);
            _display.SetFloat("_UseStereo", stereo ? 1f : 0f);

            var render = new RenderParams(_material)
            {
                camera = viewer,
                matProps = _display,
                worldBounds = new Bounds(center, Vector3.one * (diameter + 0.01f)),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false
            };
            Graphics.RenderPrimitives(render, MeshTopology.Triangles, 6, 1);
            return 6;
        }

        private void UpdateVideo(IRecord3DGpuProcessor processor, bool stereo, Record3DStereoFlow flow, int imageRotation)
        {
            _commands.Clear();
            bool rowFlow = flow != Record3DStereoFlow.BackwardWarp;
            _commands.SetComputeIntParams(_warp, "_Size", _size);
            _commands.SetComputeIntParams(_warp, "_DepthSize", _depthSize);
            _commands.SetComputeIntParam(_warp, "_DepthStride", processor.CurrentDepthStride);
            _commands.SetComputeIntParam(_warp, "_FlipY", processor.FlipY ? 1 : 0);
            Vector2 range = processor.CurrentDepthRange;
            _commands.SetComputeVectorParam(_warp, "_DepthRange", new Vector4(range.x, range.y,
                processor.RgbRingArray.width, processor.RgbRingArray.height));
            _commands.SetComputeIntParam(_warp, "_Slice", processor.CurrentRingIndex);
            _commands.SetComputeIntParam(_warp, "_UseStereo", stereo ? 1 : 0);
            _commands.SetComputeIntParam(_warp, "_UseRowFlow", rowFlow ? 1 : 0);
            _commands.SetComputeIntParam(_warp, "_ImageRotation", imageRotation);
            bool depthFiltered = processor.RawDepthFrame != null;
            _commands.SetComputeIntParam(_warp, "_EdgeAware", depthFiltered ? 1 : 0);
            // Reuse the prepared depth when switching algorithms on the same captured frame.
            if (stereo && (_lastFrame != processor.ProcessedFrameCount || !_lastStereo ||
                _lastFlipY != processor.FlipY || _lastImageRotation != imageRotation))
            {
                _commands.BeginSample("Record3D Stereo Depth");
                _commands.SetBufferData(_hasDepth, NoDepth);
                _commands.SetComputeIntParam(_warp, "_LinearInput", QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
                _commands.SetComputeIntParam(_warp, "_WifiDepthPrepared", depthFiltered ? 1 : 0);
                _commands.SetComputeTextureParam(_warp, _preprocess, "_RgbRingArray", processor.RgbRingArray);
                _commands.SetComputeTextureParam(_warp, _preprocess, "_DepthRingArray", processor.DepthRingArray);
                _commands.SetComputeTextureParam(_warp, _preprocess, "_FlowWrite", _flow);
                _commands.SetComputeBufferParam(_warp, _preprocess, "_HasDepth", _hasDepth);
                _commands.DispatchCompute(_warp, _preprocess, (_depthSize[0] + 15) / 16, (_depthSize[1] + 15) / 16, 1);
                _commands.EndSample("Record3D Stereo Depth");
            }

            if (rowFlow) RecordRowFlow(flow);
            else if (_rowWorker != null) ReleaseRowFlow();
            _commands.SetComputeTextureParam(_warp, _sample, "_RgbRingArray", processor.RgbRingArray);
            _commands.SetComputeTextureParam(_warp, _sample, "_FlowRead", _flow);
            _commands.SetComputeTextureParam(_warp, _sample, "_RowFlowRead", rowFlow ? _rowFlow : _flow);
            _commands.SetComputeBufferParam(_warp, _sample, "_HasDepth", _hasDepth);
            _commands.SetComputeTextureParam(_warp, _sample, "_Stereo", _stereo);
            _commands.DispatchCompute(_warp, _sample, (_size[2] * (stereo ? 2 : 1) + 15) / 16, (_size[3] + 15) / 16, 1);
            Graphics.ExecuteCommandBuffer(_commands);
            if (Record3DLogger.IsLoggingEnabled && (_lastFrame == uint.MaxValue || _lastFlow != flow ||
                _lastStereo != stereo))
                Record3DLogger.GPU($"Stereo Window output: {(stereo ? "reference SBS" : "mono")}, flow {flow}.");
            _lastFrame = processor.ProcessedFrameCount;
            _lastStereo = stereo;
            _lastFlipY = processor.FlipY;
            _lastFlow = flow;
            _lastImageRotation = imageRotation;
        }

        private void RecordRowFlow(Record3DStereoFlow flow)
        {
            bool symmetric = flow == Record3DStereoFlow.RowFlowV3Sym;
            int batch = symmetric ? 1 : 2;
            string model = symmetric ? "Record3DRowFlowV3Sym" : "Record3DRowFlowV2";
            if (_rowWorker == null || _workerFlow != flow)
            {
                ReleaseRowFlow();
                var asset = Resources.Load<ModelAsset>(model);
                if (asset == null) throw new InvalidOperationException($"Could not load {model}.");
                _rowInput = new Tensor<float>(new TensorShape(batch, 3, RowHeight, RowWidth), clearOnInit: false);
                _rowFlow = CreateTexture(RowWidth, RowHeight, GraphicsFormat.R16G16B16A16_SFloat, "Record3D neural flow");
                if (!_rowFlow.Create()) throw new InvalidOperationException("Could not create the neural flow texture.");
                _rowWorker = new Worker(ModelLoader.Load(asset), BackendType.GPUCompute);
                _workerFlow = flow;
                Record3DLogger.GPU($"{flow} enabled, GPUCompute, {batch} x {RowWidth}x{RowHeight}.");
            }

            _commands.BeginSample(model);
            _commands.SetComputeIntParam(_warp, "_RowFlowSymmetric", symmetric ? 1 : 0);
            _commands.SetComputeTextureParam(_warp, _prepareRowFlow, "_FlowRead", _flow);
            _commands.SetComputeBufferParam(_warp, _prepareRowFlow, "_RowInput", ComputeTensorData.Pin(_rowInput).buffer);
            _commands.DispatchCompute(_warp, _prepareRowFlow, RowWidth / 16, RowHeight / 16, 1);
            _commands.ScheduleWorker(_rowWorker, _rowInput);
            Tensor output = _rowWorker.PeekOutput();
            if (output.count != batch * RowWidth * RowHeight || !(output.dataOnBackend is ComputeTensorData gpuOutput))
                throw new InvalidOperationException($"{model} returned an incompatible GPU tensor.");
            _commands.SetComputeBufferParam(_warp, _composeRowFlow, "_RowOutput", gpuOutput.buffer);
            _commands.SetComputeTextureParam(_warp, _composeRowFlow, "_FlowRead", _flow);
            _commands.SetComputeTextureParam(_warp, _composeRowFlow, "_RowFlowWrite", _rowFlow);
            _commands.DispatchCompute(_warp, _composeRowFlow, RowWidth / 16, RowHeight / 16, 1);
            _commands.EndSample(model);
        }

        internal static bool TryGetAperture(Vector4 ray, int width, int height, float reconstructionScale, out Rect aperture)
        {
            aperture = default;
            if (!(ray.x > 0 && ray.y > 0 && width > 0 && height > 0 && reconstructionScale > 0))
                return false;

            // Unproject the full capture to the 1 m plane, then apply the reconstruction scale.
            Vector2 projectionSize = new Vector2(width * ray.x, height * ray.y) * reconstructionScale;
            Vector2 projectionMin = new Vector2(ray.z, -ray.w - height * ray.y) * reconstructionScale;
            aperture = new Rect(projectionMin, projectionSize);
            return true;
        }

        private bool EnsureTargets(int width, int height, int stride)
        {
            int depthWidth = (width + stride - 1) / stride;
            int depthHeight = (height + stride - 1) / stride;
            if (_stereo != null && _stereo.IsCreated() && _flow.IsCreated() && _size[0] == width && _size[1] == height &&
                _depthSize[0] == depthWidth && _depthSize[1] == depthHeight)
                return true;
            var input = new Vector3Int(width, height, stride);
            if (_failedSize == input) return false;

            ReleaseTargets();
            float scale = Mathf.Min(1f, Mathf.Min(SystemInfo.maxTextureSize / (2f * width), SystemInfo.maxTextureSize / (float)height));
            _size[0] = width;
            _size[1] = height;
            _size[2] = Mathf.Max(2, Mathf.FloorToInt(width * scale));
            _size[3] = Mathf.Max(2, Mathf.FloorToInt(height * scale));
            _depthSize[0] = depthWidth;
            _depthSize[1] = depthHeight;
            _flow = CreateTexture(depthWidth, depthHeight, GraphicsFormat.R16G16B16A16_SFloat, "Record3D Backward Warp flow");
            _stereo = CreateTexture(_size[2] * 2, _size[3], GraphicsFormat.R8G8B8A8_UNorm, "Record3D stereo video SBS");
            if (!_flow.Create() || !_stereo.Create())
            {
                _failedSize = input;
                Record3DLogger.GPU($"Backward Warp could not allocate textures for {width}x{height}.", Record3DLogLevel.Error);
                ReleaseTargets();
                return false;
            }

            _hasDepth = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            _lastFrame = uint.MaxValue;
            _lastStereo = false;
            Record3DLogger.GPU($"Backward Warp RGB {width}x{height}, depth {depthWidth}x{depthHeight}, output {_size[2]}x{_size[3]} per eye.");
            return true;
        }

        private static RenderTexture CreateTexture(int width, int height, GraphicsFormat format, string name)
        {
            return new RenderTexture(new RenderTextureDescriptor(width, height, format, 0) { enableRandomWrite = true })
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        private void ReleaseTargets()
        {
            _commands.Clear();
            _hasDepth?.Dispose();
            _hasDepth = null;
            DestroyTexture(_flow);
            DestroyTexture(_stereo);
            _flow = _stereo = null;
        }

        private static void DestroyTexture(RenderTexture texture)
        {
            if (texture == null) return;
            if (Application.isPlaying) Object.Destroy(texture);
            else Object.DestroyImmediate(texture);
        }

        public void Dispose()
        {
            ReleaseTargets();
            ReleaseRowFlow();
            _commands.Dispose();
        }

        private void ReleaseRowFlow()
        {
            _rowWorker?.Dispose();
            _rowWorker = null;
            _rowInput?.Dispose();
            _rowInput = null;
            DestroyTexture(_rowFlow);
            _rowFlow = null;
        }
    }
}
