# Changelog

## 0.2.7

- Publish the XR scene on `/xr/scene` and show it by itself in the XR 3D preset. The preset hides transform axes, the grid layer and other topics.
- Attach `xr_origin` directly to `world` and normalize legacy tracking frame IDs in the gateway.

## 0.2.6

- Build an independently installable Python gateway wheel with the native runtime for the current platform.
- Use `xr_origin` as the fixed XR preview frame, connect `xr_tracking` to it, and draw the headset with its pose arrow.

## 0.2.5

- Mark the XR Origin at world coordinates (0, 0, 0) and center the preview grid and camera target on it.
- Include the gateway and Windows x64 DDS runtime in the extension package, with support for staging additional native targets.

## 0.2.4

- Connect the finger chains directly to the wrist and display the palm as a small pose arrow.
- Shorten pose markers and show gaze as a ray with transform overlays hidden in the XR 3D preset.

## 0.2.3

- Open a fresh 3D panel so the built-in renderer initializes both frame selectors to `world`.

## 0.2.2

- Use the received world positions directly in the 3D preview and keep the original headers on `/xr/...`.
- Connect tracked hand and body joints, add palm surfaces, and show the headset and controller orientations.

## 0.2.1

- Open a 3D panel with XR scene topics and the tracking frame configured.

## 0.2.0

- Add the live DDS gateway, adapter address discovery, and Domain ID settings.
- Forward UTXR topics and provide a 3D tracking preview.

## 0.1.1

- Label the extension and panel UTXR.

## 0.1.0

- Add the Playground feedback and XR pose tracking panel with robot joint topic selection.
- Show MCAP recording controls when a backend recorder publishes its status.
