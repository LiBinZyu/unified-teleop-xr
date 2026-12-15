# Cyclone DDS for Unity

Native DDS publishing and subscribing in Unity through the Eclipse Cyclone DDS C API. Supports Windows x64 (Editor and standalone) and Android ARM64.

## Quick start

1. Add [TransformPosePublisher](Samples/TransformPosePublisher.cs) to any GameObject in an empty scene.
2. Set **Peer Ip** to the subscriber's IP address and match its DDS domain ID. The default domain is `0`.
3. Enter Play Mode and move the object. The sample publishes its world pose as `geometry_msgs/msg/PoseStamped` on DDS topic `rt/object/pose`, using frame `world` at up to 30 Hz.

To view the pose in ROS 2:

```sh
ros2 topic echo /object/pose
```

The native plugin owns one DDS participant per process. Initialize it with the application's domain and discovery configuration.

## Foxglove Scene sample

Add the [Foxglove Scene prefab](Samples/FoxgloveScene/FoxgloveScene.prefab) to a URP scene. It maps the fixed frame (`world` by default) to the prefab's local Transform and draws cubes, spheres, cylinders, arrows, and static GLB meshes.

- The view waits for the DDS participant created by `cdds_init` and follows it across reconnects. In UTXR, start the existing DDS publishing service. The prefab uses that service's domain, interface and peers.
- The default DDS topics are `rt/foxglove/scene` and `rt/foxglove/frame_transforms`. These readers use reliable, volatile QoS. Send the initial scene after the reader connects and use Unix timestamps for finite lifetimes.
- Publish static uncompressed triangle meshes with vertex normals as [Foxglove ROS 2 ModelPrimitive](https://github.com/foxglove/foxglove-sdk/blob/ros-v3.7.0/schemas/ros2/ModelPrimitive.msg) with embedded GLB 2.0 `data` and `media_type: model/gltf-binary`. The renderer applies the model pose, scale, frame and color override. URL-only, textured, skinned and compressed models report an import error.
- Disable the view to release its readers. Use `SetRenderingEnabled` to pause drawing while continuing to receive updates. The Unity Profiler shows draw submission under `Foxglove Scene.Render`.

## Runtime API

| File | Purpose |
| --- | --- |
| [CddsNative.cs](Runtime/CddsNative.cs) | Start and stop DDS, create writers and readers, and publish or receive messages. |
| [DdsConfig.cs](Runtime/DdsConfig.cs) | Build Cyclone DDS XML, configure logging, and create timestamps and headers. |
| [UnityRosCoordinates.cs](Runtime/UnityRosCoordinates.cs) | Convert positions and rotations between Unity and ROS, or build geometry message structs. |
| [DdsRawSample.cs](Runtime/DdsRawSample.cs) | Receive raw samples using a reusable buffer that you own. |
| [FoxgloveSceneView.cs](Runtime/Foxglove/FoxgloveSceneView.cs) | Receive and render Foxglove scene updates through the bundled native plugin. |

## Array messages and tests

`cdds_publish_float32_multi_array` publishes a ROS 2 compatible `Float32MultiArray` with an empty dimension list and zero data offset. Receivers using the old data-only IDL must update. When using `DdsRawSample`, match the reader's message type and copy any nested data you need before the next `Take` or `Dispose`.

Run **Tools > CycloneDDS > Test Array Interop** in Unity with other DDS sessions stopped. The corresponding native CTest is `arrays_and_raw_ownership`.
