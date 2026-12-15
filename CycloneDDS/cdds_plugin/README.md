# CycloneDDS Native Plugin

`cdds_plugin` provides a C API for publishing and receiving ROS 2-compatible messages over CycloneDDS. It uses DDS directly.

## Foxglove scene messages

| Type ID | Message | Purpose |
| --- | --- | --- |
| `DDS_TYPE_FOXGLOVE_MSGS_SCENE_UPDATE` (60) | `foxglove_msgs/msg/SceneUpdate` | Create, replace, or delete scene entities and define their appearance |
| `DDS_TYPE_FOXGLOVE_MSGS_FRAME_TRANSFORMS` (61) | `foxglove_msgs/msg/FrameTransforms` | Update frame relationships and object motion |

Use the generated C structs with `cdds_publish_raw` and `cdds_take_raw`. Allocate each receive buffer with `cdds_sample_alloc` and release it with `cdds_sample_free` using the same type ID. The buffer owns its nested data and may replace it on the next successful take. Endpoints take DDS wire topic names, such as `rt/foxglove/scene`.

Both modules generate the Foxglove bindings from [the shared DDS IDL](idl/foxglove_msgs/msg/dds_/). These files preserve the fields and order of the official ROS 2 IDL and apply the repository's `msg::dds_` naming convention. The source is the Humble `foxglove_msgs` package from [Foxglove `ros-v3.7.0`](https://github.com/foxglove/foxglove-sdk/releases/tag/ros-v3.7.0), commit `61d1ec0dde07a2cda222e958f31e68367841bf7b`.

For `Float32MultiArray`, `cdds_publish_float32_multi_array` sends an empty layout. Use `cdds_publish_raw` for full layout metadata. Peers built against the old data-only schema require a rebuild.

## Build

Use CMake, CycloneDDS, and a host `idlc`. Set `CMAKE_PREFIX_PATH` to the CycloneDDS install prefix. For cross-compilation, set `CycloneDDS_DIR` to the target package directory and `CDDS_HOST_IDLC` to the host executable. Run `ctest --test-dir <build> -C Release --output-on-failure` after building with `BUILD_TESTING=ON`.

The [Foxglove scene SDK](src/foxglove_scene/README.md) builds into the plugin. The [scene C API](include/cdds_scene.h) exposes it to Unity.
