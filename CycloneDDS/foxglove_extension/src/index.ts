import type { ExtensionContext, PanelExtensionContext, Time } from "@foxglove/extension";

import { parseRecorderStatus, parseTrackingFlags, Recorder, SERVICES, STATUS_TOPIC } from "./recording.mts";
import { createGatewayPanel, GATEWAY_TOPIC } from "./gateway-panel.ts";
import { PREVIEW_SCENE, previewPanel } from "./preview.mts";

const SCENE_TOPIC = "/teleop/feedback/markers";
const DEFAULT_JOINT_TOPIC = "/joint_states";
const TRACKING_TOPICS = [
  ["/xr/head/tracking_state", "Headset"],
  ["/xr/eye/tracking_state", "Eyes"],
  ["/xr/left/controller_tracking_state", "Left controller"],
  ["/xr/right/controller_tracking_state", "Right controller"],
  ["/xr/left/hand_tracking_state", "Left hand"],
  ["/xr/right/hand_tracking_state", "Right hand"],
] as const;

const CSS = `
  :host { display: block; height: 100%; }
  [hidden] { display: none !important; }
  main { box-sizing: border-box; height: 100%; overflow: auto; padding: 14px;
    color: CanvasText; background: Canvas; font: 13px/1.45 system-ui, sans-serif; }
  h2 { margin: 0 0 7px; font-size: 13px; }
  section + section { margin-top: 14px; padding-top: 12px; border-top: 1px solid GrayText; }
  dl { display: grid; grid-template-columns: minmax(9ch, auto) minmax(0, 1fr); gap: 4px 12px; margin: 0; }
  dt, dd { margin: 0; }
  dd, p, select { min-width: 0; overflow-wrap: anywhere; }
  p { margin: 7px 0 0; }
  select { max-width: 100%; }
  input[type=number] { width: 6em; }
  .gateway-addresses { white-space: pre-line; user-select: text; }
  .actions { display: flex; gap: 8px; flex-wrap: wrap; margin-top: 9px; }
  button { padding: 4px 10px; cursor: pointer; }
  button:disabled { cursor: default; }
`;

function selectedJointTopic(state: unknown): string {
  const topic = (state as { jointTopic?: unknown } | undefined)?.jointTopic;
  return typeof topic === "string" && /^\/(?:[A-Za-z_][A-Za-z0-9_]*\/)*[A-Za-z_][A-Za-z0-9_]*$/.test(topic)
    ? topic : DEFAULT_JOINT_TOPIC;
}

function listLength(message: unknown, property: "markers" | "name"): number | undefined {
  if (typeof message !== "object" || message === null) {
    return undefined;
  }
  const list = (message as Record<string, unknown>)[property];
  return Array.isArray(list) ? list.length : undefined;
}

function trackingText(flags: number | undefined): string {
  if (flags === undefined) {
    return "No data";
  }
  switch (flags & 3) {
    case 3: return "Tracked";
    case 2: return "Rotation only";
    case 1: return "Position only";
    default: return "Pose unavailable";
  }
}

function assignText(node: HTMLElement, value: string): void {
  if (node.textContent !== value) {
    node.textContent = value;
  }
}

function before(first: Time, second: Time): boolean {
  return first.sec < second.sec || (first.sec === second.sec && first.nsec < second.nsec);
}

function initPanel(context: PanelExtensionContext): () => void {
  const document = context.panelElement.ownerDocument;
  const host = document.createElement("div");
  const root = host.attachShadow({ mode: "open" });
  const style = document.createElement("style");
  style.textContent = CSS;
  const main = document.createElement("main");
  root.append(style, main);
  context.panelElement.append(host);

  function section(title: string) {
    const element = document.createElement("section");
    const heading = document.createElement("h2");
    heading.textContent = title;
    const list = document.createElement("dl");
    element.append(heading, list);
    main.append(element);
    return { element, list };
  }

  function row(list: HTMLDListElement, label: string): HTMLElement {
    const term = document.createElement("dt");
    term.textContent = label;
    const value = document.createElement("dd");
    list.append(term, value);
    return value;
  }

  const network = section("UTXR gateway");
  const gateway = createGatewayPanel(context, network.element, network.list);
  const feedback = section("Playground feedback");
  const markers = row(feedback.list, "Scene markers");
  markers.title = SCENE_TOPIC;
  const joints = row(feedback.list, "Robot joints");
  const jointSelect = document.createElement("select");
  jointSelect.setAttribute("aria-label", "Robot joint state topic");
  row(feedback.list, "Joint topic").append(jointSelect);

  const tracking = section("XR pose tracking");
  const trackingRows = new Map<string, HTMLElement>(
    TRACKING_TOPICS.map(([topic, label]) => [topic, row(tracking.list, label)]),
  );
  const preview = document.createElement("button");
  preview.type = "button";
  preview.textContent = "Add XR 3D panel";
  preview.disabled = true;
  const previewActions = document.createElement("div");
  previewActions.className = "actions";
  const previewError = document.createElement("p");
  previewError.setAttribute("role", "status");
  previewError.hidden = true;
  previewActions.append(preview);
  tracking.element.append(previewActions, previewError);
  const recording = section("MCAP recording");
  const phase = row(recording.list, "Recorder");
  const session = row(recording.list, "Session");
  const file = row(recording.list, "Saved file");
  const detail = document.createElement("p");
  detail.setAttribute("role", "status");
  const actions = document.createElement("div");
  actions.className = "actions";
  const start = document.createElement("button");
  const stop = document.createElement("button");
  start.type = stop.type = "button";
  start.textContent = "Start recording";
  stop.textContent = "Stop recording";
  actions.append(start, stop);
  recording.element.append(detail, actions);

  const recorder = new Recorder();
  const flags = new Map<string, number>();
  const lastTimes = new Map<string, Time>();
  let markerCount: number | undefined;
  let jointCount: number | undefined;
  let jointTopic = selectedJointTopic(context.initialState);
  let availableJoints: string[] = [];
  let recorderSeen = false;
  let hasStatusTopic = false;
  let source: string | undefined;
  let previousTopics: readonly { name: string }[] | undefined;
  let liveRecording = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let disposed = false;

  function refreshOptions(): void {
    const topics = [...new Set([jointTopic, ...availableJoints])];
    const old = Array.from(jointSelect.options, (option) => option.value);
    if (topics.length !== old.length || topics.some((topic, index) => old[index] !== topic)) {
      jointSelect.replaceChildren(...topics.map((topic) => {
        const option = document.createElement("option");
        option.value = option.textContent = topic;
        return option;
      }));
    }
    jointSelect.value = jointTopic;
    jointSelect.disabled = topics.length === 1;
  }

  function subscribe(): void {
    context.subscribe([GATEWAY_TOPIC, SCENE_TOPIC, jointTopic, STATUS_TOPIC, ...trackingRows.keys()].map((topic) => ({ topic })));
  }

  function draw(): void {
    clearTimeout(timer);
    timer = undefined;
    if (disposed) {
      return;
    }
    assignText(markers, markerCount === undefined ? "No data" : `${markerCount} in last update`);
    assignText(joints, jointCount === undefined ? "No data" : `${jointCount} joints`);
    for (const [topic, field] of trackingRows) {
      assignText(field, trackingText(flags.get(topic)));
    }

    const now = performance.now();
    const view = recorder.view(liveRecording, now);
    recording.element.hidden = !hasStatusTopic && !recorderSeen;
    actions.hidden = !liveRecording;
    start.disabled = !view.canStart;
    stop.disabled = !view.canStop;
    assignText(phase, view.label);
    assignText(session, view.session || "—");
    assignText(file, view.file || "—");
    assignText(detail, view.detail);
    detail.hidden = view.detail === "";
    if (Number.isFinite(view.nextDeadline)) {
      timer = setTimeout(draw, Math.max(1, Math.ceil(view.nextDeadline - now)));
    }
  }

  async function send(action: keyof typeof SERVICES): Promise<void> {
    if (disposed || !liveRecording || !context.callService) {
      return;
    }
    const command = recorder.begin(action, true, performance.now());
    if (!command) {
      return;
    }
    draw();
    try {
      const response = await context.callService(SERVICES[action], {});
      recorder.reply(command, response, performance.now());
    } catch (error) {
      const reason = error instanceof Error ? error.message : "Service unavailable.";
      recorder.failed(command, `Recorder request failed. ${reason}`, performance.now());
    }
    draw();
  }

  const onStart = () => { void send("start"); };
  const onStop = () => { void send("stop"); };
  const onPreview = () => {
    previewError.hidden = true;
    try {
      context.layout.addPanel(previewPanel(previousTopics?.map(({ name }) => name) ?? []));
    } catch (error) {
      assignText(previewError, error instanceof Error ? error.message : "Could not open the 3D panel.");
      previewError.hidden = false;
    }
  };
  const onJointTopic = () => {
    if (jointTopic === jointSelect.value || !availableJoints.includes(jointSelect.value)) {
      return;
    }
    lastTimes.delete(jointTopic);
    jointTopic = jointSelect.value;
    jointCount = undefined;
    context.saveState({ jointTopic });
    subscribe();
    refreshOptions();
    draw();
  };
  start.addEventListener("click", onStart);
  stop.addEventListener("click", onStop);
  preview.addEventListener("click", onPreview);
  jointSelect.addEventListener("change", onJointTopic);

  context.onRender = (state, done) => {
    try {
      if (disposed) {
        return;
      }
      const available = state.topics;
      liveRecording = context.callService !== undefined && (state.connection !== undefined || state.endTime === undefined);
      const currentSource = state.connection ? `${state.connection.host}:${state.connection.port}` :
        (liveRecording ? "service" : "playback");
      if (state.didSeek || currentSource !== source) {
        recorder.reset();
        gateway.reset();
        flags.clear();
        lastTimes.clear();
        markerCount = jointCount = undefined;
        recorderSeen = false;
        source = currentSource;
        previousTopics = undefined;
        hasStatusTopic = false;
        availableJoints = [];
        preview.disabled = true;
        previewError.hidden = true;
        refreshOptions();
      }
      gateway.setLive(state.connection !== undefined);
      if (available && available !== previousTopics) {
        previousTopics = available;
        const names = new Set(available.map(({ name }) => name));
        preview.disabled = !names.has(PREVIEW_SCENE);
        hasStatusTopic = names.has(STATUS_TOPIC);
        if (!hasStatusTopic) {
          recorder.reset();
          recorderSeen = false;
          lastTimes.delete(STATUS_TOPIC);
        }
        availableJoints = available.filter(({ schemaName }) =>
          schemaName === "sensor_msgs/msg/JointState" || schemaName === "sensor_msgs/JointState",
        ).map(({ name }) => name).sort();
        refreshOptions();
        for (const topic of lastTimes.keys()) {
          if (!names.has(topic)) {
            lastTimes.delete(topic);
            flags.delete(topic);
            if (topic === SCENE_TOPIC) markerCount = undefined;
            if (topic === jointTopic) jointCount = undefined;
          }
        }
      }

      const now = performance.now();
      for (const { topic, message, receiveTime } of state.currentFrame ?? []) {
        const previous = lastTimes.get(topic);
        if (previous && !before(previous, receiveTime)) {
          continue;
        }
        if (topic === GATEWAY_TOPIC) {
          const status = gateway.receive(message);
          if (!status) continue;
          if (state.connection && status.matchedChannels) {
            const matched = new Set(status.matchedChannels);
            for (const trackingTopic of flags.keys()) {
              if (!matched.has(trackingTopic)) flags.delete(trackingTopic);
            }
          }
        } else if (topic === STATUS_TOPIC) {
          const status = parseRecorderStatus(message);
          if (!status) continue;
          recorderSeen = true;
          recorder.update(status, now);
        } else if (topic === SCENE_TOPIC) {
          markerCount = listLength(message, "markers");
        } else if (topic === jointTopic) {
          jointCount = listLength(message, "name");
        } else if (trackingRows.has(topic)) {
          const value = parseTrackingFlags(message);
          if (value === undefined) flags.delete(topic);
          else flags.set(topic, value);
        } else {
          continue;
        }
        lastTimes.set(topic, receiveTime);
      }
      main.style.colorScheme = state.colorScheme ?? "light dark";
      draw();
    } finally {
      done();
    }
  };

  for (const field of ["connection", "currentFrame", "didSeek", "endTime", "topics", "colorScheme"] as const) {
    context.watch(field);
  }
  refreshOptions();
  subscribe();
  draw();

  return () => {
    disposed = true;
    clearTimeout(timer);
    recorder.reset();
    gateway.dispose();
    context.onRender = undefined;
    start.removeEventListener("click", onStart);
    stop.removeEventListener("click", onStop);
    preview.removeEventListener("click", onPreview);
    jointSelect.removeEventListener("change", onJointTopic);
    host.remove();
  };
}

export function activate(context: ExtensionContext): void {
  context.registerPanel({ name: "UTXR", initPanel });
}
