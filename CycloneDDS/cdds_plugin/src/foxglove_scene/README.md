# Foxglove Scene SDK

The SDK publishes and receives the official Foxglove ROS 2 scene messages over CycloneDDS. It manages scene entities, resolves frame transforms, and hands scene snapshots to an application renderer. CDDS builds these sources into its Unity plugin and exposes them through the [scene C API](../../include/cdds_scene.h).

| Default DDS topic | ROS 2 message | Purpose |
| --- | --- | --- |
| `rt/foxglove/scene` | `foxglove_msgs/msg/SceneUpdate` | Create, replace, and delete entities and define their appearance |
| `rt/foxglove/frame_transforms` | `foxglove_msgs/msg/FrameTransforms` | Publish frame relationships and object motion in batches |

`SceneEntity` and `FrameTransform` are nested types. A WebSocket adapter can pass a decoded single `FrameTransform` to `SceneReceiver::apply_frame_transform`, which uses the same frame history as the DDS receiver. The SDK uses the [shared Foxglove `ros-v3.7.0` IDL](../../README.md) and runs directly on CycloneDDS.

## Use

- Use `Writer<T>` to publish either generated message type. Use `SceneReceiver` with your DDS participant and call `start()`. Configure wire topic names and QoS in `SceneReceiverOptions`. The default readers use reliable, volatile QoS.
- Call `snapshot(now, fixed_frame)` with the same clock as the message timestamps. Snapshots own their entity data. Entities are scoped by topic and ID, and frame-locked entities follow the latest applicable transform.
- Pass the snapshot to `SceneRenderer` on the rendering thread. Implement `SceneRenderBackend` to create and update application render objects.

## Build

For Unity, build the [CDDS plugin](../../../cyclonedds.md#build-the-native-plugin) and use the [Foxglove Scene sample](../../../../Assets/CycloneDDS/README.md#foxglove-scene-sample).

Use CMake 3.18+, CycloneDDS 0.10.4, and a host `idlc`.

```sh
cmake -S CycloneDDS/cdds_plugin/src/foxglove_scene -B build/foxglove-scene -DCMAKE_PREFIX_PATH=/path/to/cyclonedds -DFOXGLOVE_DDS_BUILD_EXAMPLES=ON
cmake --build build/foxglove-scene --config Release
ctest --test-dir build/foxglove-scene -C Release --output-on-failure
```

Link `FoxgloveDDS::scene` for the C++17 SDK or `FoxgloveDDS::transport` for the C transport and generated bindings. Set `FOXGLOVE_DDS_BUILD_SCENE=OFF` for a C-only build. When cross-compiling, set `CycloneDDS_DIR` to the target package directory and `CDDS_HOST_IDLC` to the host compiler. See the [DDS scene example](examples/scene.cpp) for a complete publish and receive loop.
