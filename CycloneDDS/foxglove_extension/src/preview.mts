export const PREVIEW_SCENE = "/xr/scene";
const XR_ORIGIN = "xr_origin";

export function previewPanel(topicNames: readonly string[]) {
  const topics = Object.fromEntries(topicNames.map((name) => [name, { visible: false }]));
  topics[PREVIEW_SCENE] = { visible: true };
  return {
    position: "sibling",
    type: "3D",
    // The built-in 3D panel reads the initial frame settings when mounting.
    updateIfExists: false,
    getState: () => ({
      fixedFrame: "world",
      followTf: XR_ORIGIN,
      followMode: "follow-pose",
      cameraState: { perspective: true, distance: 3, targetOffset: [0, 0, 0] },
      scene: { transforms: { visible: false, showLabel: false } },
      layers: {
        grid: {
          instanceId: "grid",
          layerId: "foxglove.Grid",
          frameId: XR_ORIGIN,
          position: [0, 0, 0],
          size: 6,
          divisions: 12,
          color: "#455262",
          drawBehind: true,
          visible: false,
        },
      },
      topics,
    }),
  } as const;
}
