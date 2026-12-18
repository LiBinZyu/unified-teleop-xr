<div align="center">

<img src="./doc/UTXRtitle.svg" alt="Unified Teleop XR" width="345" />

**Turn your XR headset into a motion input device.**

Stream body, gaze, hand, and controller tracking data, navigation intent from XR device directly to ROS 2 over CycloneDDS using the prebuilt app.

<kbd>OpenXR</kbd> <kbd>CycloneDDS</kbd> <kbd>ROS 2</kbd> <kbd>Unity</kbd>

<p>
  <a href="#quick-start">Quick Start ↗</a> ·
  <a href="#architecture">Architecture ↗</a> ·
  <a href="#data">Data ↗</a> ·
  <a href="#gpu-reconstructed-spatial-video">Spatial Video ↗</a> ·
  <a href="#supported-devices">Devices ↗</a> ·
  <a href="./README_CN.md">中文 ↗</a>
</p>

<p>
  <a href="https://youtu.be/_4wzi24Caq0?si=UywEoJtzS-nXOPuz"><img src="./doc/youtube_preview.jpg" width="46%" alt="UTXR demo video"></a>
  <img src="./doc/UTXR.jpg" width="52%" alt="Unified Teleop XR">
</p>

On the left, UTXR interacts with a MuJoCo scene in real time using the Foxglove Scene API. On the right, robot teleoperation with XR controllers, hand tracking, and spatial video.

</div>

<a id="quick-start"></a>
## Quick Start

1. Install the **Meta Quest** or **PICO** APK from this repository's **Releases**.
2. Launch **Unified Teleop XR** on the headset.
3. Connect the headset and ROS 2/DDS receiver to the same reachable network. DDS discovery and traffic must be permitted by your network configuration.
4. Fill in the subscriber IPV4 in Unified Teleop XR app, toggle on the **Data Publish**.
5. In your subscriber device, discover and subscribe to XR topics.


<details>
<summary>Example commands on a ROS 2 system</summary>

ROS 2 system with `rmw_cyclonedds_cpp` installed:

```bash
export RMW_IMPLEMENTATION=rmw_cyclonedds_cpp

ros2 topic list
ros2 topic echo /xr/head/pose
```

**If you cannot see the topics:** Ensure the headset and receiver are on the same local network with multicast enabled, and verify that `rmw_cyclonedds_cpp` is configured.

</details>

<a id="why-unified-teleop-xr"></a>
## Why Unified Teleop XR?

Robot developers can read headset poses and controller data using the prebuilt app.

| You want to… | UTXR is designed to… |
| --- | --- |
| Get XR tracking into ROS 2 | Publish subscribable XR topic streams from the headset |
| Skip XR app development | Let receivers use a prebuilt Quest/PICO APK rather than a Unity project |
| Avoid a separate ROS–TCP bridge | Publish with CycloneDDS directly in the verified setup |
| Reuse a robot-side input pipeline | Keep topic structure consistent across supported devices, subject to available sensors |
| Handle imperfect tracking more deliberately | Expose tracking validity and offer optional Safeguard post-processing |

No Unity editor, ROS–TCP bridge, or custom ROS 2 packages required. The receiver only needs standard ROS 2 message packages:
- `builtin_interfaces`
- `geometry_msgs`
- `sensor_msgs`
- `std_msgs`

The XR → CycloneDDS → ROS 2 path has been validated with a CycloneDDS-based ROS 2 receiver. Releases Meta Quest and PICO application. UTXR (Unified Teleop XR) is an open-source Unity toolkit that enables developers to stream tracked motion data to ROS2 systems with minimal setup. It streams pose, velocity, and interaction data using OpenXR and CycloneDDS. It has been used for robot teleoperation, robotic-arm manipulation, remote assistance, HRI research, egocentric data collection, and deep-learning workflows.

<a id="architecture"></a>
## How It Works

A robot, ROS 2 node, simulator, or native DDS application on the same network can subscribe to the published data directly.

<img src="./doc/UnifiedTeleopXR.svg" style="display:block; margin:auto; width:100%; max-width:600px;">

<a id="data--topics"></a>
## Data

### Data Publish

<details>
<summary><b>Head Tracking</b></summary>

<pre>
/xr/head/pose                                 geometry_msgs/msg/PoseStamped
/xr/head/velocity                             geometry_msgs/msg/TwistStamped
/xr/head/tracking_state                       std_msgs/msg/UInt32
</pre>

</details>

<details>
<summary><b>Eye Tracking</b></summary>

<pre>
/xr/eye/pose                                  geometry_msgs/msg/PoseStamped
/xr/eye/tracking_state                        std_msgs/msg/UInt32
</pre>

</details>

<details>
<summary><b>Controller Tracking (Controller Mode Only)</b></summary>

<pre>
/xr/left/controller_pose                      geometry_msgs/msg/PoseStamped
/xr/left/controller_velocity                  geometry_msgs/msg/TwistStamped
/xr/left/controller_tracking_state            std_msgs/msg/UInt32
/xr/right/controller_pose                     geometry_msgs/msg/PoseStamped
/xr/right/controller_velocity                 geometry_msgs/msg/TwistStamped
/xr/right/controller_tracking_state           std_msgs/msg/UInt32
</pre>

</details>

<details>
<summary><b>Controller Joy and Virtual Gamepad</b></summary>

<pre>
/xr/controller/input                          sensor_msgs/msg/Joy
</pre>

![](./doc/handgamepad.png)

`axes`: 8 float32 values.
<pre>
/xr/controller/input/axes[0]                  Left stick X
/xr/controller/input/axes[1]                  Left stick Y
/xr/controller/input/axes[2]                  Left trigger
/xr/controller/input/axes[3]                  Left grip
/xr/controller/input/axes[4]                  Right stick X
/xr/controller/input/axes[5]                  Right stick Y
/xr/controller/input/axes[6]                  Right trigger
/xr/controller/input/axes[7]                  Right grip
</pre>
`buttons`: 6 int32 values, `1` held and `0` released. Joy publishes when at least one input is available. Unavailable slots retain their zero defaults.
<pre>
/xr/controller/input/buttons[0]               X (left primary button)
/xr/controller/input/buttons[1]               Y (left secondary button)
/xr/controller/input/buttons[2]               A (right primary button)
/xr/controller/input/buttons[3]               B (right secondary button)
/xr/controller/input/buttons[4]               Left stick click
/xr/controller/input/buttons[5]               Right stick click
</pre>


</details>

<details>
<summary><b>Hand (Hand Mode Only)</b></summary>

<pre>
/xr/left/hand_joints                          std_msgs/msg/Float32MultiArray
/xr/left/hand_velocity                        geometry_msgs/msg/TwistStamped
/xr/left/hand_tracking_state                  std_msgs/msg/UInt32
/xr/right/hand_joints                         std_msgs/msg/Float32MultiArray
/xr/right/hand_velocity                       geometry_msgs/msg/TwistStamped
/xr/right/hand_tracking_state                 std_msgs/msg/UInt32
</pre>

208 float32 values per hand: 26 joint records only. Left hand shown; replace `left` with `right` for the right hand.

<pre>
/xr/left/hand_joints/data[0]                      Palm tracking state
/xr/left/hand_joints/data[1]                      Palm position x
/xr/left/hand_joints/data[2]                      Palm position y
/xr/left/hand_joints/data[3]                      Palm position z
/xr/left/hand_joints/data[4]                      Palm orientation qx
/xr/left/hand_joints/data[5]                      Palm orientation qy
/xr/left/hand_joints/data[6]                      Palm orientation qz
/xr/left/hand_joints/data[7]                      Palm orientation qw
</pre>

Each joint uses 8 values: `tracking state, x, y, z, qx, qy, qz, qw`. Joint i starts at `data[8*i]` in [OpenXR joint order](https://registry.khronos.org/OpenXR/specs/1.0/man/html/XrHandJointEXT.html).

<pre>
i = 0                                            Palm
i = 1                                            Wrist
i = 2…5                                          Thumb
i = 6…10                                         Index
i = 11…15                                        Middle
i = 16…20                                        Ring
i = 21…25                                        Little
</pre>

Finger order: Metacarpal, Proximal, Intermediate, Distal, Tip; Thumb has no Intermediate. The joint-state Pose bit is `2`; invalid poses are zeroed. Arrays have no timestamp.

Whole-hand flags are sent separately in `hand_tracking_state/data`. Linear and angular velocity are sent in the separate `hand_velocity/twist/linear` and `hand_velocity/twist/angular` fields. Velocity-validity bits are sampled only when hand velocity is enabled.

</details>

<details>
<summary><b>Body Tracking</b></summary>

<pre>
/xr/body/poses                                std_msgs/msg/Float32MultiArray
</pre>

`data` contains 168 float32 values for the 24 SMPL joints below. Joint `i` starts at `data[7*i]` and stores `x, y, z, qx, qy, qz, qw` in that order. Positions and orientations are in world space. When tracking is unavailable, all values are zero.

<pre>
 0 Pelvis     6 Spine2    12 Neck        18 L_Elbow
 1 L_Hip      7 L_Ankle   13 L_Collar    19 R_Elbow
 2 R_Hip      8 R_Ankle   14 R_Collar    20 L_Wrist
 3 Spine1     9 Spine3    15 Head        21 R_Wrist
 4 L_Knee    10 L_Foot    16 L_Shoulder  22 L_Hand
 5 R_Knee    11 R_Foot    17 R_Shoulder  23 R_Hand
</pre>

</details>

<details>
<summary><b>Goal Pose</b></summary>

<pre>
/xr/goal_pose                                 geometry_msgs/msg/PoseStamped
</pre>

 On the 2D map, press to place the goal, drag to aim, and release to publish in the scene's fixed frame (`world` by default).

</details>

<details>
<summary>Other details</summary>

Tracking messages with a header use `frame_id = xr_origin`. Coordinates are converted to X-forward, Y-left, Z-up; positions are in meters, velocity in rad/s.

**Controller pose and Hand pose tracking are mutually exclusive.** Head and eye topics are shared. Changing mode stops publishing; restart manually.

`tracking_state.data` retains Unity's `InputTrackingState` bits: position `1`, rotation `2`, linear velocity `4`, angular velocity `8`, linear acceleration `16`, angular acceleration `32`. Pose requires both position and rotation; velocity requires both linear and angular velocity. Messages with unavailable inputs are skipped.

QoS: poses, velocities and joint arrays use BestEffort / Volatile / KeepLast(1); tracking state uses Reliable / TransientLocal / KeepLast(1); Joy uses Reliable / Volatile / KeepLast(10).

</details>

<p>
  <img src="./doc/UTXR-body.jpg" width="55%" alt="Body tracking demo in XR Subscriber">
  <img src="./doc/xr-subscriber-monitor.png" width="43%" alt="XR Subscriber Data Monitor">
</p>

The two figures show the [XR Subscriber](./CycloneDDS/subscriber/) interface when receiving dds messages from UTXR. This tool is made to debug and implemented a custom method to subscribe via c-plugin.

### Scene API

Enable **Data Publish** to receive Foxglove-standard scenes over CycloneDDS for the 3D view and 2D map as what is shown in this [Mujoco implememtation video](https://youtu.be/_4wzi24Caq0?si=UywEoJtzS-nXOPuz). Data publish and Scene api uses the same target backend IP address for now.

<details>
<summary><b>Scene Update</b></summary>

<pre>
/foxglove/scene                               foxglove_msgs/msg/SceneUpdate
</pre>

[SceneUpdate](https://docs.foxglove.dev/docs/sdk/schemas/scene-update)

</details>

<details>
<summary><b>Scene Entity</b></summary>

[`SceneEntity`](https://docs.foxglove.dev/docs/sdk/schemas/scene-entity) appears in the [`SceneUpdate`](https://docs.foxglove.dev/docs/sdk/schemas/scene-update) message schema.

</details>

<details>
<summary><b>Scene Entity Deletion</b></summary>

[`SceneEntityDeletion`](https://docs.foxglove.dev/docs/sdk/schemas/scene-entity-deletion) appears in the [`SceneUpdate`](https://docs.foxglove.dev/docs/sdk/schemas/scene-update) message schema.

</details>

<details>
<summary><b>Scene Primitives</b></summary>

Primitives appear in the [`SceneEntity`](https://docs.foxglove.dev/docs/sdk/schemas/scene-entity) message schema.

Supported in UTXR:
[CubePrimitive](https://docs.foxglove.dev/docs/sdk/schemas/cube-primitive) · [SpherePrimitive](https://docs.foxglove.dev/docs/sdk/schemas/sphere-primitive) · [CylinderPrimitive](https://docs.foxglove.dev/docs/sdk/schemas/cylinder-primitive) · [ArrowPrimitive](https://docs.foxglove.dev/docs/sdk/schemas/arrow-primitive) · [ModelPrimitive](https://docs.foxglove.dev/docs/sdk/schemas/model-primitive)

Will support later
[LinePrimitive](https://docs.foxglove.dev/docs/sdk/schemas/line-primitive) · [TriangleListPrimitive](https://docs.foxglove.dev/docs/sdk/schemas/triangle-list-primitive) · [TextPrimitive](https://docs.foxglove.dev/docs/sdk/schemas/text-primitive)

</details>

<details>
<summary><b>Frame Transforms</b></summary>

<pre>
/foxglove/frame_transforms                    foxglove_msgs/msg/FrameTransforms
</pre>

[FrameTransforms](https://docs.foxglove.dev/docs/sdk/schemas/frame-transforms)

Default fixed frame: `world`. Publish transform chains connecting entity frames to it.

</details>

<details>
<summary><b>Frame Transform</b></summary>

[`FrameTransform`](https://docs.foxglove.dev/docs/sdk/schemas/frame-transform) appears in the [`FrameTransforms`](https://docs.foxglove.dev/docs/sdk/schemas/frame-transforms) message schema.

For a single transform, publish a one-element array on `/foxglove/frame_transforms`.

</details>

<details>
<summary>Other details</summary>

DDS topics: `rt/foxglove/scene`, `rt/foxglove/frame_transforms`. QoS: Reliable / Volatile / KeepLast(64). Send the initial scene after connection and use Unix timestamps.

UTXR limits: 512 entities, 256 primitives per basic shape per entity, 16 models and 4 MiB of model data per entity.

</details>

### Safeguard Mode

Safeguard mode applies safety post-processing to raw OpenXR input data, primarily the left and right controller/hand poses. It is designed to reduce unsafe or invalid output when:

- Controller or hand tracking is lost during operation.
- A controller is dropped to the floor.
- Hand/controller motion exceeds a configured human-motion limit.
- A controller is left stationary somewhere and should no longer be treated as being held.

### Body Tracking

The PICO Body Tracking and Meta XR Core Body Tracking providers read joint poses from their respective platforms. Effortless Fullbody IK uses Final IK to estimate a full-body skeleton from tracked head and hand poses, with an extensible setup for different platforms and tracking inputs.

To keep the prebuilt releases cross-platform and easy to use, body tracking is currently disabled in those builds. Developers can configure it in Unity and build from source.

<a id="video"></a>
## GPU-Reconstructed Spatial Video

An iPhone Pro RGB-D stream can be transmitted over Wi-Fi and reconstructed as spatial video for point-cloud or mesh visualization. Reconstruction runs in GPU compute shaders.

Place an iPhone Pro at the remote site to share a spatial view of the environment and preserve a sense of distance between the camera and surrounding objects. This can improve spatial awareness during teleoperation.

This input source is dependent on the [Record3D App](https://record3d.app/) by Marek Simonik. Wi-Fi transmit is a paid feature on this iOS App. To use this feature on UTXR, you have to purchase this feature on the [App Store](https://apps.apple.com/us/app/record3d-3d-videos/id1477716895?ls=1).

<div align="center">
  <img src="./doc/UTXRSpatialVideo1.gif" style="width:100%; max-width:800px; border-radius: 16px; border: 1px solid #E4E4E8;">
</div>

<a id="devices--compatibility"></a>
## Supported Devices

- Meta Quest 3
- Meta Quest 3S
- Meta Quest Pro
- Meta Quest 2
- PICO 4 Ultra
- PICO 4 / PICO 4 Pro / Enterprise

<details><summary>More On The Way</summary>
PCVR<br>
Meta VR Glasses<br>
PICO Space Pro<br>
SteamVR<br>
HTC VIVE Focus<br>
HTC VIVE XR Elite<br>
Valve Index<br>
HTC VIVE Pro / Pro 2<br>
PS VR2<br>
</details>

## License

UTXR's own code is available under the [MIT License](LICENSE). Third-party components follow their [own licenses](THIRD_PARTY_NOTICES.md).

For questions, suggestions, or support, open an issue or email [rob.bingru.li@outlook.com](mailto:rob.bingru.li@outlook.com).
