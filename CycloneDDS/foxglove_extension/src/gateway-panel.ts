import type { PanelExtensionContext } from "@foxglove/extension";

export const GATEWAY_TOPIC = "/utxr/gateway/status";
const CONFIGURE = "/utxr/gateway/configure";
const HEARTBEAT_TIMEOUT = 3500;
const APPLY_TIMEOUT = 8000;

type Interface = { address: string; name: string; loopback: boolean; link_local: boolean; bound: boolean };
type GatewayStatus = {
  domain: number;
  interface: string;
  state: string;
  hostname: string;
  platform: string;
  configurable: boolean;
  matched_topics: number;
  matchedChannels?: string[];
  active_topics: string[];
  interfaces: Interface[];
  request: string;
  requestError: string;
  error: string;
};

function object(value: unknown): Record<string, unknown> | undefined {
  return value !== null && typeof value === "object" ? value as Record<string, unknown> : undefined;
}

function validDomain(value: unknown): value is number {
  return typeof value === "number" && Number.isInteger(value) && value >= 0 && value <= 232;
}

function parse(value: unknown): GatewayStatus | undefined {
  const data = object(value);
  if (!data || !validDomain(data.domain) || typeof data.interface !== "string" ||
      typeof data.state !== "string" || typeof data.hostname !== "string" || typeof data.platform !== "string" ||
      typeof data.configurable !== "boolean" || typeof data.matched_topics !== "number" ||
      !Array.isArray(data.active_topics) || !Array.isArray(data.interfaces) ||
      typeof data.request !== "string" || typeof data.error !== "string") {
    return undefined;
  }
  const interfaces = data.interfaces.filter((entry): entry is Interface => {
    const adapter = object(entry);
    return typeof adapter?.address === "string" && typeof adapter.name === "string" &&
      typeof adapter.loopback === "boolean" && typeof adapter.link_local === "boolean" && typeof adapter.bound === "boolean";
  });
  return { domain: data.domain, interface: data.interface, state: data.state, hostname: data.hostname,
    platform: data.platform, configurable: data.configurable, matched_topics: data.matched_topics,
    active_topics: data.active_topics.filter((topic): topic is string => typeof topic === "string"),
    matchedChannels: Array.isArray(data.matched_channels)
      ? data.matched_channels.filter((topic): topic is string => typeof topic === "string")
      : undefined,
    interfaces, request: data.request, requestError: typeof data.request_error === "string" ? data.request_error : "",
    error: data.error };
}

const LABELS: Record<string, string> = {
  active: "Receiving UTXR samples",
  discovered: "DDS publishers matched · waiting for samples",
  waiting: "Gateway ready · waiting for UTXR",
  error: "DDS unavailable",
};

function show(element: HTMLElement, value: string): void {
  if (element.textContent !== value) element.textContent = value;
}

export function createGatewayPanel(context: PanelExtensionContext, element: HTMLElement, list: HTMLDListElement) {
  const doc = element.ownerDocument;
  function row(label: string): HTMLElement {
    const term = doc.createElement("dt");
    term.textContent = label;
    const value = doc.createElement("dd");
    list.append(term, value);
    return value;
  }
  const statusCell = row("Status");
  const machine = row("Gateway host");
  const traffic = row("DDS traffic");
  const addressList = row("UTXR target IPv4");
  addressList.classList.add("gateway-addresses");
  const domain = doc.createElement("input");
  domain.type = "number";
  domain.min = "0";
  domain.max = "232";
  domain.step = "1";
  domain.value = "0";
  domain.setAttribute("aria-label", "DDS Domain ID");
  row("Domain ID").append(domain);
  const adapter = doc.createElement("select");
  adapter.setAttribute("aria-label", "DDS network interface");
  row("Bind interface").append(adapter);
  const button = doc.createElement("button");
  button.type = "button";
  button.textContent = "Apply DDS settings";
  const feedback = doc.createElement("p");
  feedback.setAttribute("role", "status");
  const actions = doc.createElement("div");
  actions.className = "actions";
  actions.append(button);
  element.append(actions, feedback);

  let status: GatewayStatus | undefined;
  let receipt = 0;
  let live = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let pending: { id: string; deadline: number } | undefined;
  let edited = false;
  let disposable = false;
  let notice = "";
  let previousOptions = "";

  function draw(): void {
    clearTimeout(timer);
    if (disposable) return;
    const now = performance.now();
    const fresh = live && status !== undefined && now - receipt < HEARTBEAT_TIMEOUT;
    if (pending && now >= pending.deadline) {
      pending = undefined;
      notice = "Settings confirmation timed out. Check the gateway status before retrying.";
    }
    const current = status;
    const options = [{value: "", label: "Automatic"}, ...(current?.interfaces ?? []).map((item) => ({
      value: item.address, label: `${item.name} · ${item.address}${item.loopback ? " (local only)" : ""}`,
    }))];
    if (current?.interface && !options.some(({ value }) => value === current.interface)) {
      options.push({ value: current.interface, label: `${current.interface} (unavailable)` });
    }
    const signature = JSON.stringify(options);
    if (signature !== previousOptions) {
      const value = adapter.value;
      adapter.replaceChildren(...options.map((option) => {
        const node = doc.createElement("option");
        node.value = option.value;
        node.textContent = option.label;
        return node;
      }));
      adapter.value = options.some((item) => item.value === value) ? value : (current?.interface ?? "");
      previousOptions = signature;
    }
    if (!edited && !pending) {
      domain.value = String(current?.domain ?? 0);
      adapter.value = current?.interface ?? "";
    }
    const allowed = fresh && current?.configurable === true && !pending && context.callService !== undefined;
    domain.disabled = !allowed;
    adapter.disabled = !allowed;
    button.disabled = !allowed || !validDomain(domain.valueAsNumber);
    show(statusCell, fresh && current ? (LABELS[current.state] ?? current.state) :
      live && current ? "Gateway heartbeat lost" : "Connect to the UTXR gateway");
    show(machine, current ? `${current.hostname} · ${current.platform}` : "—");
    show(traffic, fresh && current ? `${current.matched_topics} matched · ${current.active_topics.length} receiving` : "—");
    traffic.title = current?.active_topics.join("\n") ?? "";
    show(addressList, fresh && current ? current.interfaces.filter((item) => !item.loopback).map((item) =>
      `${item.address}  ${item.name}${item.bound ? " · listening" : ""}${item.link_local ? " · link-local" : ""}`,
    ).join("\n") || "No non-loopback IPv4 found" : "—");
    show(feedback, pending ? "Applying DDS settings…" : notice || current?.error ||
      (!current ? "Open a Foxglove WebSocket connection to ws://127.0.0.1:8766." : ""));
    feedback.hidden = feedback.textContent === "";
    const due = Math.min(fresh ? receipt + HEARTBEAT_TIMEOUT : Infinity, pending?.deadline ?? Infinity);
    if (Number.isFinite(due)) timer = setTimeout(draw, Math.max(1, Math.ceil(due - now)));
  }

  async function apply(): Promise<void> {
    if (disposable || button.disabled || !context.callService || !validDomain(domain.valueAsNumber)) return;
    const id = crypto.randomUUID();
    const request = { request: id, domain: domain.valueAsNumber, interface: adapter.value };
    pending = { id, deadline: performance.now() + APPLY_TIMEOUT };
    notice = "";
    draw();
    try {
      const response = object(await context.callService(CONFIGURE, request));
      if (pending?.id === id && response?.success !== true) {
        pending = undefined;
        notice = typeof response?.message === "string" ? response.message : "Unexpected gateway response.";
      }
    } catch (error) {
      if (pending?.id === id) {
        pending = undefined;
        notice = error instanceof Error ? error.message : "Gateway service unavailable.";
      }
    }
    draw();
  }

  const onEdit = () => { edited = true; draw(); };
  const onApply = () => { void apply(); };
  domain.addEventListener("input", onEdit);
  adapter.addEventListener("change", onEdit);
  button.addEventListener("click", onApply);
  draw();

  return {
    setLive(value: boolean) { if (live !== value) { live = value; draw(); } },
    receive(value: unknown) {
      const next = parse(value);
      if (!next) return undefined;
      status = next;
      receipt = performance.now();
      if (pending?.id === next.request) {
        pending = undefined;
        edited = false;
        notice = next.requestError;
      }
      draw();
      return next;
    },
    reset() {
      status = undefined;
      pending = undefined;
      edited = false;
      notice = "";
      draw();
    },
    dispose() {
      disposable = true;
      pending = undefined;
      clearTimeout(timer);
      domain.removeEventListener("input", onEdit);
      adapter.removeEventListener("change", onEdit);
      button.removeEventListener("click", onApply);
    },
  };
}
