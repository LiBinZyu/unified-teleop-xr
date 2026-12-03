using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Record3D.Tests
{
    public class Record3DStereoWindowTests
    {
        [Test]
        public void GizmoHidesNearTheRecord3DOriginAndRespectsTheManualSwitch()
        {
            var owner = new GameObject("Record3D Debug Preview");
            var camera = Camera.main;
            var cameraObject = camera == null ? new GameObject("Gizmo Test Camera", typeof(Camera)) : null;
            if (cameraObject != null)
            {
                cameraObject.tag = "MainCamera";
                camera = cameraObject.GetComponent<Camera>();
            }
            Vector3 originalCameraPosition = camera.transform.position;
            try
            {
                owner.transform.position = new Vector3(4, 2, -3);
                camera.transform.position = owner.transform.position + Vector3.forward;
                var manager = owner.AddComponent<Record3DManager>();
                manager.Mode = RenderingMode.StereoWindow;
                using var visualizer = new Record3DCoordinateVisualizer(owner.transform, manager);
                Assert.That(visualizer.IPhoneTrackerObject.activeInHierarchy, Is.True);
                Assert.That(visualizer.OriginObject.activeInHierarchy, Is.True);

                camera.transform.position = owner.transform.position + Vector3.right * 0.5f;
                visualizer.UpdateGizmoVisibility();
                Assert.That(visualizer.IPhoneTrackerObject.activeInHierarchy, Is.False);
                Assert.That(visualizer.OriginObject.activeInHierarchy, Is.False);
                Assert.That(visualizer.Show3DGizmo, Is.True, "Approaching the origin does not change the manual setting.");
                manager.Mode = RenderingMode.Points;
                camera.transform.position = owner.transform.position + Vector3.right * 0.51f;
                visualizer.UpdateGizmoVisibility();
                Assert.That(visualizer.IPhoneTrackerObject.activeInHierarchy, Is.True);
                visualizer.Show3DGizmo = false;
                visualizer.UpdateGizmoVisibility();
                Assert.That(visualizer.IPhoneTrackerObject.activeInHierarchy, Is.False);
            }
            finally
            {
                camera.transform.position = originalCameraPosition;
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void ApertureUsesTheFullOneMeterIntrinsicsProjectionAndReconstructionScale()
        {
            var ray = new Vector4(1f / 400, 1f / 400, -0.4f, -0.2f);
            Assert.That(Record3DStereoWindow.TryGetAperture(ray, 400, 200, 1f, out Rect near), Is.True);
            Assert.That(near.width, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(near.height, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(near.center.x, Is.EqualTo(0.1f).Within(1e-5f));
            Assert.That(near.center.y, Is.EqualTo(-0.05f).Within(1e-5f));
            Assert.That(Record3DStereoWindow.TryGetAperture(ray, 400, 200, 2f, out Rect scaled), Is.True);
            Assert.That(scaled.width, Is.EqualTo(2f).Within(1e-5f));
            Assert.That(scaled.height, Is.EqualTo(1f).Within(1e-5f));
            Assert.That((scaled.center - 2 * near.center).sqrMagnitude, Is.LessThan(1e-8f));
        }

        [Test]
        public void StereoVideoSwitchNotifiesOnlyOnChange()
        {
            var owner = new GameObject("Record3D Video Settings");
            try
            {
                var manager = owner.AddComponent<Record3DManager>();
                var changes = new System.Collections.Generic.List<bool>();
                manager.OnStereoVideoChanged += changes.Add;
                manager.SetStereoVideoEnabled(false);
                manager.SetStereoVideoEnabled(false);
                manager.SetStereoVideoEnabled(true);
                Assert.That(changes, Is.EqualTo(new[] { false, true }));
                Assert.That(manager.StereoVideoEnabled, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void IntrinsicsPreserveRaysWhenBothStreamDimensionsChange()
        {
            float[] intrinsics = { 800, 0, 0, 0, 900, 0, 320, 480, 1 };
            Assert.That(Record3DCoordinateConverter.TryComputeUnprojection(intrinsics, 640, 960, 640, 960, out var original));
            Assert.That(Record3DCoordinateConverter.TryComputeUnprojection(intrinsics, 320, 640, 640, 960, out var resized));
            Assert.That(256 * resized.x + resized.z, Is.EqualTo(512 * original.x + original.z).Within(1e-6f));
            Assert.That(128 * resized.y + resized.w, Is.EqualTo(192 * original.y + original.w).Within(1e-6f));
            intrinsics[0] = float.NaN;
            Assert.That(Record3DCoordinateConverter.TryComputeUnprojection(intrinsics, 320, 640, 640, 960, out _), Is.False);
        }

        [TestCase(ShaderCompilerPlatform.Vulkan, "STEREO_INSTANCING_ON")]
        [TestCase(ShaderCompilerPlatform.GLES3x, "STEREO_MULTIVIEW_ON")]
        public void AndroidShadersCompileForStereo(ShaderCompilerPlatform platform, string stereoKeyword)
        {
            var display = Resources.Load<Material>("Record3DStereoWindow");
            AssertCompiled(display.shader, 0, platform, new[] { stereoKeyword }, ShaderType.Vertex);
            AssertCompiled(display.shader, 0, platform, new[] { stereoKeyword }, ShaderType.Fragment);
        }

        private static void AssertCompiled(Shader shader, int passIndex, ShaderCompilerPlatform platform, string[] keywords,
            ShaderType stage)
        {
            var pass = ShaderUtil.GetShaderData(shader).GetSubshader(0).GetPass(passIndex);
            var result = pass.CompileVariant(stage, keywords, platform, BuildTarget.Android);
            Assert.That(result.Success, Is.True, string.Join("\n", result.Messages.Select(message => message.message)));
            if (stage == ShaderType.Vertex)
                Assert.That(result.ShaderData, Is.Not.Empty);
        }

        [Test]
        public void StereoVideoUsesReferenceDisparityAndDisplaysTheWholeFrame()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            const int edge = 128;
            // WebRTC transports depth in encoded sRGB code values. Magenta ruler markers are 64 px
            // apart, which at 1 m and 64 px focal length places their centers exactly 1 m apart.
            var source = new Texture2D(edge * 2, edge, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var pixels = new Color32[edge * edge * 2];
            for (int y = 0; y < edge; y++)
            {
                for (int x = 0; x < edge; x++)
                {
                    int index = y * edge * 2 + x;
                    bool ruler = Mathf.Abs(x - 32) <= 1 || Mathf.Abs(x - 96) <= 1;
                    // Saturated green hue = 1 m, green + mid blue = 1.251 m. The latter catches sRGB conversion.
                    pixels[index] = new Color32(0, 255, (byte)(x < 8 ? 128 : 0), 255);
                    pixels[index + edge] = ruler ? new Color32(255, 0, 255, 255) : new Color32(0, (byte)(y < 64 ? 255 : 0), 0, 255);
                }
            }
            source.SetPixels32(pixels);
            source.Apply();

            var viewerObject = new GameObject("Stereo Window Test Viewer");
            var anchorObject = new GameObject("Record3D Test Anchor");
            var cameraTarget = new RenderTexture(edge, edge, 24, RenderTextureFormat.ARGB32);
            try
            {
                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = RenderingMode.RoomScan };
                processor.Initialize(edge, edge, 2);
                processor.ProcessFrame(source, new Record3DMetadataInfo
                {
                    unprojection = new Vector4(1f / 64, 1f / 64, -1, -1),
                    minDepth = 0.25f,
                    maxDepth = 4f,
                    poseMatrix = Matrix4x4.identity
                });
                Assert.That(processor.CurrentRingIndex, Is.EqualTo(1));
                var depthReadback = AsyncGPUReadback.Request(processor.DepthRingArray, 0);
                depthReadback.WaitForCompletion();
                Assert.That(depthReadback.hasError, Is.False);
                Assert.That(depthReadback.GetData<float>(1)[0], Is.EqualTo(1.251f).Within(0.002f));
                processor.Mode = RenderingMode.StereoWindow;
                processor.ClearKeyframes();
                Assert.That(processor.CurrentRingIndex, Is.EqualTo(1));

                using var window = new Record3DStereoWindow();
                var settings = Record3DStereoWindowSettings.Default;
                settings.viewer = viewerObject.AddComponent<Camera>();
                settings.viewer.enabled = false;
                settings.distanceMeters = 2f;
                Assert.That(window.Render(processor, settings, null), Is.GreaterThan(0));

                var sbsReadback = AsyncGPUReadback.Request(window.StereoTexture, 0);
                sbsReadback.WaitForCompletion();
                Assert.That(sbsReadback.hasError, Is.False);
                var sbs = sbsReadback.GetData<Color32>();
                var testPixel = sbs[64 * edge * 2 + 64];
                Assert.That(testPixel.a, Is.EqualTo(255), "A valid surface should be visible through the window.");
                int markerLeftEye = FindLeftMarker(sbs, edge, 0);
                int markerRightEye = FindLeftMarker(sbs, edge, edge);
                // Reference disparity is 0.2 at 1 m, with 2.5% divergence and 0.5 convergence.
                Assert.That(markerRightEye - markerLeftEye, Is.EqualTo(1));
                Assert.That(sbs[96 * edge * 2 + 64].g, Is.GreaterThan(sbs[32 * edge * 2 + 64].g),
                    "The render texture must present the top of the captured image at the top of the window.");

                Assert.That(window.Render(processor, settings, null, imageRotation: 1), Is.GreaterThan(0));
                var rotatedSbs = ReadColors(window.StereoTexture);
                int seam = (edge / 2) * edge * 2 + edge / 2;
                Assert.That(Mathf.Abs(rotatedSbs[seam].g - rotatedSbs[seam + edge].g), Is.GreaterThan(70),
                    "Disparity at 90 degrees moves along capture Y, which is horizontal on the rotated display.");
                int interior = 96 * edge * 2;
                for (int x = 0; x < edge; x++)
                    Assert.That(rotatedSbs[interior + x].r, Is.EqualTo(rotatedSbs[interior + edge + x].r),
                        "Vertical markers in the capture must not shift sideways in capture coordinates at 90 degrees.");

                // Exercise the same entry point that switches the live renderer and presents the material.
                using var renderer = new Record3DRenderer { Mode = RenderingMode.StereoWindow, StereoWindow = settings };
                settings.viewer.clearFlags = CameraClearFlags.SolidColor;
                settings.viewer.backgroundColor = Color.red;
                settings.viewer.targetTexture = cameraTarget;
                settings.viewer.nearClipPlane = 0.01f;
                settings.viewer.fieldOfView = 65;
                var anchor = anchorObject.transform;
                anchor.SetPositionAndRotation(new Vector3(4f, 2f, -3f), Quaternion.Euler(0f, 38f, 0f));
                settings.viewer.transform.SetPositionAndRotation(anchor.position, anchor.rotation);
                renderer.Render(processor, anchor);
                Assert.That(renderer.LastVertexCount, Is.GreaterThan(0));
                settings.viewer.Render();
                var cameraReadback = AsyncGPUReadback.Request(cameraTarget, 0, TextureFormat.RGBA32);
                cameraReadback.WaitForCompletion();
                Assert.That(cameraReadback.hasError, Is.False);
                var screen = cameraReadback.GetData<Color32>();
                Assert.That(screen[96 * edge + 64].g, Is.GreaterThan(180), "The camera should see the upper green half through the material.");
                Assert.That(screen[edge - 1].r, Is.GreaterThan(180), "The camera background should remain visible outside the aperture.");
                renderer.ImageRotation = 1;
                renderer.Render(processor, anchor);
                settings.viewer.Render();
                cameraReadback = AsyncGPUReadback.Request(cameraTarget, 0, TextureFormat.RGBA32);
                cameraReadback.WaitForCompletion();
                Assert.That(cameraReadback.hasError, Is.False);
                screen = cameraReadback.GetData<Color32>();
                Assert.That(screen[64 * edge + 96].g, Is.GreaterThan(180), "At 90 degrees clockwise the green top moves to the right.");
                Assert.That(screen[64 * edge + 32].g, Is.LessThan(75));

                settings.viewer.orthographic = true;
                settings.viewer.orthographicSize = 1.25f;
                int GreenPixelsAtDistance(float distance)
                {
                    settings.distanceMeters = distance;
                    renderer.StereoWindow = settings;
                    renderer.Render(processor, anchor);
                    settings.viewer.Render();
                    var result = AsyncGPUReadback.Request(cameraTarget, 0, TextureFormat.RGBA32);
                    result.WaitForCompletion();
                    Assert.That(result.hasError, Is.False);
                    int count = 0;
                    foreach (Color32 color in result.GetData<Color32>())
                        if (color.g > 180) count++;
                    return count;
                }
                int nearPixels = GreenPixelsAtDistance(1f);
                Assert.That(nearPixels, Is.GreaterThan(0));
                Assert.That(GreenPixelsAtDistance(2f), Is.EqualTo(nearPixels));
                settings.viewer.farClipPlane = 1.5f;
                Assert.That(GreenPixelsAtDistance(2f), Is.Zero, "An unchanged size must still move beyond the camera clip plane.");
                foreach (var mode in new[] { RenderingMode.Points, RenderingMode.Mesh, RenderingMode.RoomScan, RenderingMode.StereoWindow })
                {
                    renderer.Mode = mode;
                    Assert.That(renderer.LastVertexCount, Is.Zero);
                    processor.Mode = mode;
                    renderer.Render(processor, anchor);
                    Assert.That(renderer.LastVertexCount, Is.GreaterThan(0), $"Could not switch to {mode}.");
                }
            }
            finally
            {
                Object.DestroyImmediate(cameraTarget);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(viewerObject);
                Object.DestroyImmediate(anchorObject);
            }
        }

        [Test]
        public void BackwardWarpFillsAnIsolatedDepthHoleWithTheReferenceDisparity()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            const int edge = 32;
            var viewer = new GameObject("Depth Hole Viewer", typeof(Camera));
            var source = new Texture2D(edge * 2, edge, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var pixels = new Color32[edge * edge * 2];
            for (int y = 0; y < edge; y++)
            for (int x = 0; x < edge; x++)
            {
                int i = y * edge * 2 + x;
                pixels[i] = x == 16 && y == 16 ? Color.black : Color.green;
                pixels[i + edge] = Color.white;
            }
            source.SetPixels32(pixels);
            source.Apply();
            try
            {
                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = RenderingMode.StereoWindow };
                processor.Initialize(edge, edge, 2);
                processor.ProcessFrame(source, MetricMetadata(32, edge, edge));
                using var window = new Record3DStereoWindow();
                var settings = Record3DStereoWindowSettings.Default;
                settings.viewer = viewer.GetComponent<Camera>();
                settings.viewer.enabled = false;
                Assert.That(window.Render(processor, settings, null), Is.GreaterThan(0));
                var read = AsyncGPUReadback.Request(window.FlowTexture, 0, TextureFormat.RGBAFloat);
                read.WaitForCompletion();
                Assert.That(read.hasError, Is.False);
                var center = read.GetData<Color>()[16 * edge + 16];
                Assert.That(center.a, Is.EqualTo(1f));
                Assert.That(center.b, Is.EqualTo(0.2f).Within(0.001f));
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(viewer);
            }
        }

        [Test]
        public void NoDepthPlaysTheEntireOriginalRgbFrameInBothEyes()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            const int width = 32;
            const int height = 64;
            var viewer = new GameObject("Video Test Viewer", typeof(Camera));
            var source = new Texture2D(width * 2, height, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var pixels = new Color32[width * height * 2];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                Color32 color = y < height / 2 ? Color.red : Color.green;
                if (x >= width / 2) color = y < height / 2 ? Color.blue : Color.black;
                pixels[y * width * 2 + x] = Color.green;
                pixels[y * width * 2 + x + width] = color;
            }
            source.SetPixels32(pixels);
            source.Apply();

            try
            {
                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = RenderingMode.StereoWindow };
                processor.Initialize(width, height, 2);
                processor.ProcessFrame(source, MetricMetadata(32, width, height));
                using var window = new Record3DStereoWindow();
                var settings = Record3DStereoWindowSettings.Default;
                settings.viewer = viewer.GetComponent<Camera>();
                settings.viewer.enabled = false;
                Assert.That(window.Render(processor, settings, null), Is.GreaterThan(0));
                ReadColors(window.StereoTexture);

                // Invalidate a whole frame while the same RGB still matches the temporal history.
                for (int y = 0; y < height; y++)
                    Array.Clear(pixels, y * width * 2, width);
                source.SetPixels32(pixels);
                source.Apply();
                processor.ProcessFrame(source, MetricMetadata(32, width, height));
                window.Render(processor, settings, null);

                var result = ReadColors(window.StereoTexture);
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width * 2; x++)
                {
                    int sourceIndex = (height - 1 - y) * width * 2 + x % width + width;
                    Assert.That(result[y * width * 2 + x], Is.EqualTo(pixels[sourceIndex]),
                        $"Source pixel ({x % width}, {height - 1 - y}) was lost.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(viewer);
            }
        }

        [TestCase(RenderingMode.Points)]
        [TestCase(RenderingMode.Mesh)]
        [TestCase(RenderingMode.RoomScan)]
        public void OptionalDepthFilterRejectsIsolatedJumps(RenderingMode mode)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            const int edge = 8;
            var source = new Texture2D(edge * 2, edge, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var pixels = new Color32[edge * edge * 2];
            try
            {
                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = mode, EnableTemporalFusion = true };
                processor.Initialize(edge, edge, 4);
                processor.Anchors = 2; // RoomScan also wraps within a smaller window than the allocated ring.

                float Submit(float depth, Color32 rgb, bool cornerHole = false)
                {
                    Color32 encoded = depth > 0f ? Color.HSVToRGB(depth / 3f, 1f, 1f) : Color.black;
                    for (int y = 0; y < edge; y++)
                    {
                        Array.Fill(pixels, encoded, y * edge * 2, edge);
                        Array.Fill(pixels, rgb, y * edge * 2 + edge, edge);
                    }
                    if (cornerHole) pixels[0] = Color.black;
                    source.SetPixels32(pixels);
                    source.Apply();
                    processor.ProcessFrame(source, MetricMetadata(8, edge, edge));
                    return ReadDepth(processor.DepthRingArray, processor.CurrentRingIndex);
                }

                Assert.That(Submit(1f, Color.white), Is.EqualTo(1f).Within(0.002f));
                Assert.That(Submit(0.5f, Color.white), Is.EqualTo(1f).Within(0.002f));
                Assert.That(ReadDepth(processor.RawDepthFrame, 0), Is.EqualTo(0.5f).Within(0.002f));
                Assert.That(Submit(1f, Color.white), Is.EqualTo(1f).Within(0.002f));
                Assert.That(Submit(1.04f, Color.white), Is.EqualTo(1.008f).Within(0.002f));
                Assert.That(Submit(0.5f, Color.white), Is.EqualTo(1.008f).Within(0.002f));
                Assert.That(Submit(0.5f, Color.white), Is.EqualTo(0.668f).Within(0.002f));
                Assert.That(Submit(1f, Color.black), Is.EqualTo(1f).Within(0.002f));
                Assert.That(Submit(1f, Color.black, cornerHole: true), Is.EqualTo(1f).Within(0.002f));
                Assert.That(ReadDepth(processor.RawDepthFrame, 0), Is.Zero);
                Assert.That(Submit(1f, Color.black, cornerHole: true), Is.Zero);
                Assert.That(Submit(1f, Color.black), Is.EqualTo(1f).Within(0.002f));
                Assert.That(Submit(0f, Color.black), Is.Zero);

                processor.EnableTemporalFusion = false;
                Assert.That(Submit(1f, Color.white), Is.EqualTo(1f).Within(0.002f));
                Assert.That(Submit(0.5f, Color.white), Is.EqualTo(0.5f).Within(0.002f));
                Assert.That(processor.RawDepthFrame, Is.Null);
                processor.EnableTemporalFusion = true;
                Assert.That(Submit(1f, Color.white), Is.EqualTo(1f).Within(0.002f));
                processor.ClearKeyframes();
                Assert.That(Submit(0.5f, Color.white), Is.EqualTo(0.5f).Within(0.002f));
            }
            finally
            {
                Object.DestroyImmediate(source);
            }
        }

        [TestCase(Record3DStereoFlow.BackwardWarp)]
        [TestCase(Record3DStereoFlow.RowFlowV2)]
        [TestCase(Record3DStereoFlow.RowFlowV3Sym)]
        public void StereoUsesTheSelectedFlowInsideAPartialDepthHole(Record3DStereoFlow method)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            const int width = 192;
            const int height = 48;
            var source = new Texture2D(width * 2, height, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var viewer = new GameObject("Depth Hole Video Viewer", typeof(Camera));
            var pixels = new Color32[width * height * 2];
            try
            {
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int index = y * width * 2 + x;
                    pixels[index] = x < width / 2 ? Color.green : Color.black;
                    pixels[index + width] = x % 2 == 0 ? Color.white : Color.black;
                }
                source.SetPixels32(pixels);
                source.Apply();

                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = RenderingMode.StereoWindow };
                using var window = new Record3DStereoWindow();
                processor.Initialize(width, height, 2);
                processor.ProcessFrame(source, MetricMetadata(width, width, height));
                var settings = Record3DStereoWindowSettings.Default;
                settings.viewer = viewer.GetComponent<Camera>();
                settings.viewer.enabled = false;
                settings.flow = method;
                Assert.That(window.Render(processor, settings, null), Is.GreaterThan(0));
                Assert.That(window.ActiveFlow, Is.EqualTo(method));

                var result = ReadColors(window.StereoTexture);
                int row = height / 2 * width * 2;
                int changed = 0;
                for (int x = 3 * width / 4; x < width - 2; x++)
                {
                    Color32 original = pixels[width + x];
                    if (!result[row + x].Equals(original)) changed++;
                    if (!result[row + width + x].Equals(original)) changed++;
                }
                Assert.That(changed, Is.GreaterThan(0));
                if (method == Record3DStereoFlow.BackwardWarp)
                {
                    // Missing depth is zero disparity in the reference.
                    int x = 3 * width / 4;
                    float shiftPixels = 0.025f * 0.5f * (width - 1) * 0.5f;
                    int expected = Mathf.RoundToInt(Mathf.Abs(shiftPixels - 1) * 255);
                    Assert.That((int)result[row + x].r, Is.EqualTo(expected).Within(1));
                    Assert.That((int)result[row + width + x].r, Is.EqualTo(expected).Within(1));
                }
                Assert.That(result[row + width / 4], Is.Not.EqualTo(pixels[width + width / 4]),
                    "Depth on the valid side should still move the image.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(viewer);
            }
        }

        [TestCase(Record3DStereoFlow.BackwardWarp)]
        [TestCase(Record3DStereoFlow.RowFlowV2)]
        [TestCase(Record3DStereoFlow.RowFlowV3Sym)]
        public void DepthFilterSwitchChangesRenderedStereoEdgeJitter(Record3DStereoFlow flow)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            const int width = 384;
            const int height = 32;
            var viewer = new GameObject("Depth Filter A/B Viewer", typeof(Camera));
            var source = new Texture2D(width * 2, height, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var pixels = new Color32[width * height * 2];
            try
            {
                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = RenderingMode.StereoWindow };
                using var window = new Record3DStereoWindow();
                processor.Initialize(width, height, 2);
                var settings = Record3DStereoWindowSettings.Default;
                settings.viewer = viewer.GetComponent<Camera>();
                settings.viewer.enabled = false;
                settings.flow = flow;
                for (int y = 0; y < height; y++)
                {
                    Array.Fill(pixels, (Color32)Color.black, y * width * 2 + width, width / 2);
                    Array.Fill(pixels, (Color32)Color.white, y * width * 2 + width + width / 2, width / 2);
                }

                float Measure(bool enabled)
                {
                    processor.EnableTemporalFusion = enabled;
                    var previous = new byte[width / 2];
                    float movement = 0;
                    for (int frame = 0; frame < 16; frame++)
                    {
                        Color32 depth = Color.HSVToRGB((frame % 2 == 0 ? 0.30f : 0.32f) / 3f, 1f, 1f);
                        for (int y = 0; y < height; y++) Array.Fill(pixels, depth, y * width * 2, width);
                        source.SetPixels32(pixels);
                        source.Apply();
                        processor.ProcessFrame(source, MetricMetadata(width, width, height));
                        window.Render(processor, settings, null);
                        Assert.That(window.ActiveFlow, Is.EqualTo(flow));
                        var request = AsyncGPUReadback.Request(window.StereoTexture, 0, width / 4, width / 2, height / 2, 1, 0, 1);
                        request.WaitForCompletion();
                        Assert.That(request.hasError, Is.False);
                        var row = request.GetData<Color32>();
                        float difference = 0;
                        for (int x = 0; x < row.Length; x++)
                        {
                            difference += Mathf.Abs(row[x].r - previous[x]);
                            previous[x] = row[x].r;
                        }
                        if (frame >= 10) movement += difference;
                    }
                    return movement / 6f;
                }

                float off = Measure(false);
                float on = Measure(true);
                TestContext.WriteLine($"Stereo edge mean frame difference. Off: {off:F2}, on: {on:F2}.");
                Assert.That(off, Is.GreaterThan(20f));
                Assert.That(on, Is.LessThan(off * 0.25f));
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(viewer);
            }
        }

        [TestCase(380, 16, false, 1)]
        [TestCase(381, 16, false, 2)]
        [TestCase(12, 381, true, 2)]
        [TestCase(582, 222, false, 3)]
        public void StereoDownsamplesOnlyDepthOnTheEncodedBlockGrid(int width, int height, bool flip, int stride)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            var viewer = new GameObject("Depth Grid Viewer", typeof(Camera));
            var source = new Texture2D(width * 2, height, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var pixels = new Color32[width * height * 2];
            Color32 green = Color.HSVToRGB(1f / 3f, 1f, 1f);
            Color32 teal = Color.HSVToRGB(1.2f / 3f, 1f, 1f);
            Color32 near = Color.HSVToRGB(0.18f / 3f, 1f, 1f);
            Color32 invalid = Color.HSVToRGB(2.98f / 3f, 1f, 1f);
            try
            {
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = y * width * 2 + x;
                    pixels[i] = y == height - 1 && flip ? near : ((x + y) % 2 == 0 ? green : teal);
                    pixels[i + width] = (x % 2 == 0 && y < height / 2) ? Color.red : Color.blue;
                }
                if (stride == 2)
                {
                    Color32 front = Color.HSVToRGB(0.55f / 3f, 1f, 1f);
                    Color32 back = Color.HSVToRGB(1.85f / 3f, 1f, 1f);
                    for (int y = 2; y < 4; y++)
                    {
                        pixels[y * width * 2 + 2] = front;
                        pixels[y * width * 2 + 3] = back;
                        var desaturated = new Color32(153, 139, 129, 255);
                        pixels[y * width * 2 + 4] = pixels[y * width * 2 + 5] = desaturated;
                    }
                }

                using var processor = new Record3DGpuProcessor
                {
                    FlipY = flip, Mode = RenderingMode.StereoWindow, EnableTemporalFusion = true
                };
                processor.Initialize(width, height, 2);
                var metadata = MetricMetadata(32, width, height);
                if (flip) metadata.minDepth = 0.14f;
                source.SetPixels32(pixels);
                source.Apply();
                processor.ProcessFrame(source, metadata);
                var depthSize = new Vector2Int((width + stride - 1) / stride, (height + stride - 1) / stride);
                Assert.That(processor.CurrentDepthStride, Is.EqualTo(stride));
                Assert.That(new Vector2Int(processor.RawDepthFrame.width, processor.RawDepthFrame.height), Is.EqualTo(depthSize));
                float expectedRaw = stride == 3 ? 1.08f : stride == 2 ? 1.09091f : 1f;
                Assert.That(ReadDepth(processor.RawDepthFrame, 0, 0, flip ? 1 : 0),
                    Is.EqualTo(expectedRaw).Within(0.002f));
                if (width % 2 != 0)
                    Assert.That(ReadDepth(processor.RawDepthFrame, 0, depthSize.x - 1, 0), Is.EqualTo(1.09091f).Within(0.002f));
                if (flip)
                    Assert.That(ReadDepth(processor.RawDepthFrame, 0), Is.EqualTo(0.18f).Within(0.002f));
                if (stride == 2)
                {
                    int row = flip ? depthSize.y - 2 : 1;
                    Assert.That(ReadDepth(processor.RawDepthFrame, 0, 1, row), Is.EqualTo(0.55f).Within(0.002f));
                    Assert.That(ReadDepth(processor.RawDepthFrame, 0, 2, row), Is.Zero);
                }

                using var window = new Record3DStereoWindow();
                var settings = Record3DStereoWindowSettings.Default;
                settings.viewer = viewer.GetComponent<Camera>();
                settings.viewer.enabled = false;
                Assert.That(window.Render(processor, settings, null), Is.GreaterThan(0));
                Assert.That(new Vector2Int(window.FlowTexture.width, window.FlowTexture.height), Is.EqualTo(depthSize));
                Assert.That(window.StereoTexture.width, Is.EqualTo(width * 2));
                Assert.That(window.StereoTexture.height, Is.EqualTo(height));
                // The red marker decodes to no depth even when compressed hue wraps toward 3 m.
                for (int y = 0; y < height; y++)
                    Array.Fill(pixels, invalid, y * width * 2, width);
                source.SetPixels32(pixels);
                source.Apply();
                processor.ProcessFrame(source, metadata);
                Assert.That(ReadDepth(processor.DepthRingArray, 0), Is.Zero);
                window.Render(processor, settings, null);
                var result = ReadColors(window.StereoTexture);
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width * 2; x++)
                {
                    int sourceY = flip ? y : height - 1 - y;
                    Assert.That(result[y * width * 2 + x], Is.EqualTo(pixels[sourceY * width * 2 + width + x % width]));
                }

                processor.Mode = RenderingMode.Points;
                processor.ProcessFrame(source, metadata);
                Assert.That(processor.CurrentDepthStride, Is.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(viewer);
            }
        }

        [Test]
        public void WifiRefinementFillsFromTheMatchingSideAndUsesTheCapturedDepthRange()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            const int edge = 32;
            var viewer = new GameObject("WiFi Depth Edge Viewer", typeof(Camera));
            var source = new Texture2D(edge * 2, edge, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var pixels = new Color32[edge * edge * 2];
            try
            {
                Color32 front = Color.HSVToRGB(0.6f / 3f, 1f, 1f);
                Color32 back = Color.HSVToRGB(1.5f / 3f, 1f, 1f);
                var backColor = new Color32(255, 223, 255, 255);
                for (int y = 0; y < edge; y++)
                for (int x = 0; x < edge; x++)
                {
                    int index = y * edge * 2 + x;
                    pixels[index] = x >= 14 && x <= 16 ? Color.black : x < 14 ? front : back;
                    pixels[index + edge] = x < 16 ? (Color32)Color.white : backColor;
                }
                source.SetPixels32(pixels);
                source.Apply();
                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = RenderingMode.StereoWindow };
                using var window = new Record3DStereoWindow();
                processor.Initialize(edge, edge, 2);
                var settings = Record3DStereoWindowSettings.Default;
                settings.viewer = viewer.GetComponent<Camera>();
                settings.viewer.enabled = false;
                var metadata = MetricMetadata(edge, edge, edge);
                metadata.minDepth = 0.14f;
                metadata.maxDepth = 2.90f;

                float ReadHole(bool filterEnabled)
                {
                    processor.EnableTemporalFusion = filterEnabled;
                    processor.ProcessFrame(source, metadata);
                    Assert.That(window.Render(processor, settings, null), Is.GreaterThan(0));
                    var read = AsyncGPUReadback.Request(window.FlowTexture, 0, 15, 1, 16, 1, 0, 1, TextureFormat.RGBAFloat);
                    read.WaitForCompletion();
                    Assert.That(read.hasError, Is.False);
                    return read.GetData<Color>()[0].b;
                }

                float Normalize(float depth) =>
                    (1f / depth - 1f / metadata.maxDepth) / (1f / metadata.minDepth - 1f / metadata.maxDepth);
                Assert.That(ReadHole(false), Is.LessThan(Normalize(0.9f)));
                Assert.That(ReadHole(true), Is.EqualTo(Normalize(0.6f)).Within(0.005f));
                metadata.minDepth = 0.5f;
                Assert.That(ReadHole(true), Is.EqualTo(Normalize(0.6f)).Within(0.005f));
                metadata.minDepth = 0.8f;
                Assert.That(ReadHole(true), Is.EqualTo(Normalize(1.5f)).Within(0.005f));
                Assert.That(ReadDepth(processor.RawDepthFrame, 0, 8, 16), Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(viewer);
            }
        }

        [Test]
        public void RowFlowV2RunsBothEyesOnTheGpuAndFallsBackToOriginalVideoWithoutDepth()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");

            const int edge = 32;
            var viewer = new GameObject("RowFlow V2 Viewer", typeof(Camera));
            var source = new Texture2D(edge * 2, edge, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None);
            var pixels = new Color32[edge * edge * 2];
            try
            {
                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = RenderingMode.StereoWindow };
                using var window = new Record3DStereoWindow();
                processor.Initialize(edge, edge, 2);
                for (int y = 0; y < edge; y++)
                {
                    Array.Fill(pixels, (Color32)Color.green, y * edge * 2, edge);
                    for (int x = 0; x < edge; x++)
                        pixels[y * edge * 2 + edge + x] = x % 2 == 0 ? Color.white : Color.black;
                }
                source.SetPixels32(pixels);
                source.Apply();
                processor.ProcessFrame(source, MetricMetadata(32, edge, edge));
                var settings = Record3DStereoWindowSettings.Default;
                settings.viewer = viewer.GetComponent<Camera>();
                settings.viewer.enabled = false;
                settings.flow = Record3DStereoFlow.RowFlowV3Sym;
                Assert.That(window.Render(processor, settings, null), Is.GreaterThan(0));
                Assert.That(window.ActiveFlow, Is.EqualTo(Record3DStereoFlow.RowFlowV3Sym));
                var symRead = AsyncGPUReadback.Request(window.RowFlowTexture, 0, 128, 1, 96, 1, 0, 1, TextureFormat.RGBAFloat);
                symRead.WaitForCompletion();
                Assert.That(symRead.hasError, Is.False);
                var symShift = symRead.GetData<Color>()[0];
                Assert.That(symShift.r, Is.EqualTo(0.00753149f).Within(0.00005f));
                Assert.That(symShift.g, Is.EqualTo(-symShift.r));

                settings.flow = Record3DStereoFlow.RowFlowV2;
                Assert.That(window.Render(processor, settings, null), Is.GreaterThan(0));
                Assert.That(window.RowFlowTexture, Is.Not.Null, "The model must execute, not silently fall back.");
                var read = AsyncGPUReadback.Request(window.RowFlowTexture, 0, 128, 1, 96, 1, 0, 1, TextureFormat.RGBAFloat);
                read.WaitForCompletion();
                Assert.That(read.hasError, Is.False);
                var shift = read.GetData<Color>()[0];
                // ONNX Runtime reference on a 0.2 normalized disparity plane for both eyes.
                Assert.That(shift.r, Is.EqualTo(0.00749687f).Within(0.00005f));
                Assert.That(shift.g, Is.EqualTo(-0.00749687f).Within(0.00005f));

                // At an asymmetric depth edge, the two model passes can give different hole-side corrections.
                Color32 front = Color.HSVToRGB(0.45f / 3f, 1f, 1f);
                for (int y = 0; y < edge; y++) Array.Fill(pixels, front, y * edge * 2, edge / 3);
                source.SetPixels32(pixels);
                source.Apply();
                processor.ProcessFrame(source, MetricMetadata(32, edge, edge));
                window.Render(processor, settings, null);
                var row = AsyncGPUReadback.Request(window.RowFlowTexture, 0, 0, 256, 96, 1, 0, 1, TextureFormat.RGBAFloat);
                row.WaitForCompletion();
                Assert.That(row.hasError, Is.False);
                float asymmetry = 0f;
                foreach (var flow in row.GetData<Color>()) asymmetry = Mathf.Max(asymmetry, Mathf.Abs(flow.r + flow.g));
                Assert.That(asymmetry, Is.GreaterThan(0.0003f));

                settings.flow = Record3DStereoFlow.BackwardWarp;
                window.Render(processor, settings, null);
                Assert.That(window.RowFlowTexture, Is.Null);
                settings.flow = Record3DStereoFlow.RowFlowV3Sym;
                for (int y = 0; y < edge; y++) Array.Clear(pixels, y * edge * 2, edge);
                source.SetPixels32(pixels);
                source.Apply();
                processor.ProcessFrame(source, MetricMetadata(32, edge, edge));
                window.Render(processor, settings, null);
                var result = ReadColors(window.StereoTexture);
                for (int i = 0; i < result.Length; i++)
                    Assert.That(result[i], Is.EqualTo((Color32)(i % 2 == 0 ? Color.white : Color.black)));
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(viewer);
            }
        }

        private static float ReadDepth(RenderTexture texture, int slice, int x = 0, int y = 0)
        {
            var request = AsyncGPUReadback.Request(texture, 0, x, 1, y, 1, slice, 1);
            request.WaitForCompletion();
            Assert.That(request.hasError, Is.False);
            return request.GetData<float>()[0];
        }

        private static Color32[] ReadColors(RenderTexture texture)
        {
            var request = AsyncGPUReadback.Request(texture, 0);
            request.WaitForCompletion();
            Assert.That(request.hasError, Is.False);
            return request.GetData<Color32>().ToArray();
        }

        private static Record3DMetadataInfo MetricMetadata(float focal, int width, int height)
        {
            return new Record3DMetadataInfo
            {
                unprojection = new Vector4(1f / focal, 1f / focal, -width / (2f * focal), -height / (2f * focal)),
                minDepth = 0.25f,
                maxDepth = 4f,
                poseMatrix = Matrix4x4.identity
            };
        }

        [TestCase(RenderingMode.StereoWindow)]
        [TestCase(RenderingMode.Points)]
        [TestCase(RenderingMode.Mesh)]
        [TestCase(RenderingMode.RoomScan)]
        public void SharpenChangesTheSharedRgbRingInEveryMode(RenderingMode mode)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Requires a graphics device with compute and readback.");
            const int size = 32;
            var source = new Texture2D(size * 2, size, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None);
            try
            {
                var colors = new Color32[size * size * 2];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    byte value = x < size / 2 ? (byte)80 : (byte)176;
                    colors[y * size * 2 + size + x] = new Color32(value, value, value, 255);
                }
                source.SetPixels32(colors);
                source.Apply();
                using var processor = new Record3DGpuProcessor { FlipY = false, Mode = mode };
                processor.Initialize(size, size, 2);
                Color32[] Capture(float strength)
                {
                    processor.RgbSharpen = strength;
                    processor.ProcessFrame(source, MetricMetadata(size, size, size));
                    var request = AsyncGPUReadback.Request(processor.RgbRingArray, 0, TextureFormat.RGBA32);
                    request.WaitForCompletion();
                    Assert.That(request.hasError, Is.False);
                    return request.GetData<Color32>(processor.CurrentRingIndex).ToArray();
                }
                var plain = Capture(0);
                var sharp = Capture(1);
                int row = size * (size / 2);
                Assert.That(sharp[row + 15].r, Is.LessThan(plain[row + 15].r));
                Assert.That(sharp[row + 16].r, Is.GreaterThan(plain[row + 16].r));
                Assert.That(sharp[row + 4], Is.EqualTo(plain[row + 4]));
                Assert.That(sharp[row], Is.EqualTo(plain[row]), "The packed depth half must not bleed into RGB.");
            }
            finally
            {
                Object.DestroyImmediate(source);
            }
        }

        private static int FindLeftMarker(Unity.Collections.NativeArray<Color32> sbs, int edge, int offset)
        {
            for (int x = 0; x < edge / 2; x++)
                if (sbs[edge / 2 * edge * 2 + offset + x].r > 180) return x;
            Assert.Fail("Left ruler marker missing.");
            return 0;
        }

    }
}
