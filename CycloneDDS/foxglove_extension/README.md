# UTXR for Foxglove

The UTXR panel displays the DDS gateway status, headset tracking, scene activity, and the selected robot's joint feedback. It accepts a live Foxglove WebSocket source or an MCAP with the same telemetry topics.

## Connect a UTXR headset

On the computer that receives DDS, install Python 3.10 or later. Start the gateway on the host that the headset can reach. The `.foxe` includes the gateway and the available native libraries. Run these commands from the installed extension directory (`~/.foxglove-studio/extensions/utxr.utxr-playground-<version>`) or from a directory where you extracted the `.foxe` ZIP archive.

```text
python -m pip install -r gateway/requirements.txt
python gateway/gateway.py
```

From a source checkout, use `gateway-requirements.txt` and `gateway.py` directly. Foxglove loads the visualization extension and connects to the separately started gateway.

### Install the Python gateway wheel

The gateway can also be installed independently of the Foxglove extension. Install the wheel that matches the Python process on the gateway host. Pip installs the declared Foxglove SDK and psutil dependencies.

```text
python -m pip install utxr_foxglove_gateway-0.2.6-py3-none-win_amd64.whl
python -m utxr_foxglove_gateway --domain 0
```

To build a wheel, run `npm run package` followed by `python build_wheel.py` on the target host. The builder selects that host's native runtime from the `.foxe` and sets the wheel's platform tag. Linux wheels must be built for a compatible libc and distribution baseline. The receiving computer can run the Python gateway while a separate computer runs Foxglove.

In Foxglove Desktop, choose **Open connection → Foxglove WebSocket** and enter `ws://127.0.0.1:8766` when running on the gateway host. Add the **UTXR** panel. Under **UTXR target IPv4**, copy the active address on the headset's reachable network into UTXR's Target IP. Keep Domain ID `0` on both ends by default. The listen addresses are refreshed when adapters change. `127.0.0.1` is available for local testing from the same computer.

**Gateway ready** means DDS is listening. **DDS publishers matched** means compatible UTXR endpoints were discovered. **Receiving UTXR samples** requires actual telemetry within the last three seconds. The panel shows active adapters and marks which addresses are listening. `Automatic` binds all active non-loopback IPv4 addresses, or loopback when it is the only option. Select an individual adapter to constrain DDS to a wired or wireless link. **Apply DDS settings** restarts only the DDS readers. The Foxglove connection stays open, and the gateway attempts to restore the previous setting if initialization fails.

To see XR tracking, click **Add XR 3D panel** in the UTXR panel. The preset shows only `/xr/scene`, with `world` as the Fixed frame and `xr_origin` as the Display frame. Transform axes and other topics are hidden. The scene marks the origin at (0, 0, 0).

The gateway publishes `world → xr_origin` on `/utxr/preview_frame` even when the headset is idle. The two frames share the same position and orientation. Headset, eye, controller, hand and body geometry all use `xr_origin`. The gateway also maps older XR tracking frame IDs to `xr_origin` on its `/xr/...` topics. Each finger connects from the wrist through its metacarpal to its tip. The preview reads the palm arrow from OpenXR joint 0 and publishes the wrist transform as `utxr/<side>/hand_joints/joint_1`. A line shows the gaze direction. `/teleop/feedback/markers` carries the robot backend's scene feedback.

Use `--domain`, `--interface`, and optionally `--peer` for command-line settings. `--peer` is the headset's IPv4 for mutual unicast discovery. The WebSocket `--host` is independent of the DDS interface. Binding the WebSocket to a LAN address allows remote viewing and leaves DDS configuration on the gateway host. Use `--port` to choose a different WebSocket port.

| Gateway Python process | Native Cyclone DDS package |
| --- | --- |
| Windows x64 | `win32-x64` contains the repository's `cdds_plugin.dll` and `ddsc.dll`. |
| Windows ARM64 | Use x64 Python under Windows emulation with `win32-x64`. |
| macOS Intel / Apple Silicon | Stage `darwin-x64` / `darwin-arm64` with a thin `libcdds_plugin.dylib` and its matching runtime. |
| Linux x86-64 / ARM64 | Stage `linux-x64` / `linux-arm64` with `libcdds_plugin.so` and its matching runtime. Build for the target's libc and distribution baseline. |

### Build the native bundle for another host

Build the shared Cyclone DDS 0.10.4 runtime as in the [subscriber build](../subscriber/README.md#build-the-gateway-on-linux-or-macos). Build on each target OS and architecture. From this extension's source directory, point `CMAKE_PREFIX_PATH` at that Cyclone DDS installation and replace `darwin-arm64` with the corresponding target from the table.

```sh
cmake -S ../subscriber -B native-build/darwin-arm64 -DCMAKE_BUILD_TYPE=Release -DCMAKE_PREFIX_PATH=/absolute/path/to/cyclonedds -DUTXR_BUNDLE_RUNTIME=ON
cmake --build native-build/darwin-arm64 --config Release
cmake --install native-build/darwin-arm64 --config Release --prefix "$PWD/native-package/darwin-arm64"
npm run package
```

The packager includes each staged native target in the same `.foxe`. The gateway chooses a target using the OS and Python process architecture. Use `--library <path>` to supply a compatible library explicitly. Android ARM64 libraries belong to the headset app. The host gateway needs a build for its own OS.

The bundled Cyclone DDS license is in `licenses/CycloneDDS.txt`. [Cyclone DDS 0.10.4 source](https://github.com/eclipse-cyclonedds/cyclonedds/tree/0.10.4).

## Windows installation

1. Open the generated `.foxe` in `dist/` with Foxglove Desktop. Sign into an organization where you have a Developer seat.
2. Add the **UTXR** panel to a layout. Connect to your backend's Foxglove WebSocket endpoint or open a recording. Layouts containing the old **UTXR Playground** panel need to add the renamed panel once.
3. Add Foxglove's built-in **3D** panel. Select the backend's fixed frame and enable `/teleop/feedback/markers`. Provide the corresponding `/tf` and `/tf_static` when the scene uses multiple frames. The UTXR panel shows the number of markers in the most recent update. The 3D panel draws the scene.

Build from this directory with Node.js 22.18 or later.

```powershell
npm ci
npm test
npm run package
```

## Live topics

| Topic | ROS 2 type | Purpose |
| --- | --- | --- |
| `/teleop/feedback/markers` | `visualization_msgs/msg/MarkerArray` | Backend scene geometry for the 3D panel and activity in the extension. |
| `/tf`, `/tf_static` | `tf2_msgs/msg/TFMessage` | Frame transforms consumed by Foxglove's 3D panel. |
| `/joint_states` or a namespaced equivalent | `sensor_msgs/msg/JointState` | Measured or simulated joint feedback. Select a topic in **Joint topic**. |
| `/xr/{head,eye}/tracking_state`, `/xr/{left,right}/{controller,hand}_tracking_state` | `std_msgs/msg/UInt32` | Operator tracking. Bits 0 and 1 indicate position and rotation. |

The backend owns the Playground scene, task state, and robot adapters. The Foxglove connection supplies observability. The XR headset consumes the backend scene and spatial transforms via the native DDS scene SDK. The panel's ROS topics and the headset's DDS feedback are two views of the same backend state. [Native scene SDK](../cdds_plugin/src/foxglove_scene/README.md)

## Optional recording controls

The workspace currently contains the extension-side contract. Deploy a backend recorder to enable this section. A recording can include simulated or measured robot joints, task state, and the scene topics. Include XR inputs when you need to reconstruct operator intent or diagnose tracking and latency.

| Endpoint | ROS 2 type | Contract |
| --- | --- | --- |
| `/utxr/recording/start` | `std_srvs/srv/Trigger` | Start a new session when idle. Repeated requests during the same start must leave one recorder running. |
| `/utxr/recording/stop` | `std_srvs/srv/Trigger` | Stop the active session and finalize its file. Repeated stop requests must be safe. |
| `/utxr/recording/status` | `diagnostic_msgs/msg/DiagnosticArray` | Send the current state on change and periodically during a live session, including while idle. |

The Bridge connection must expose the two services to the panel. Return the standard `{ success, message }` `Trigger` response. A successful response acknowledges the request. The panel confirms the outcome from the status topic.

Publish a `DiagnosticStatus` entry named `utxr_recorder`. Use its `message` field for human-readable details and its `values` for these key-value pairs.

- `state` is `idle`, `starting`, `recording`, `stopping`, `completed`, or `error`. `error` is terminal and permits a new start.
- `session_id` is a unique ID for each start. Keep it through `completed` or a session-specific `error`.
- `file_path` names the finalized MCAP. Publish `completed` with this field after the writer has closed successfully.

Send status about once a second so the panel can distinguish an idle recorder from a missing connection. The panel disables controls after 5 seconds without status and expires an unconfirmed request after 15 seconds. It displays recorded status read-only when opening an MCAP. The recorder stays on the backend across panel or desktop shutdown. [ROS 2 MCAP recording](https://mcap.dev/guides/getting-started/ros-2)
