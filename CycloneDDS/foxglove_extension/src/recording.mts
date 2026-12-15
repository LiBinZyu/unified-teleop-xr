export const STATUS_TOPIC = "/utxr/recording/status";
export const SERVICES = {
  start: "/utxr/recording/start",
  stop: "/utxr/recording/stop",
} as const;

const STATUS_MAX_AGE_MS = 5_000;
const COMMAND_TIMEOUT_MS = 15_000;
const STATES = ["idle", "starting", "recording", "stopping", "completed", "error"] as const;

type Phase = (typeof STATES)[number];
type Action = keyof typeof SERVICES;

type Status = {
  phase: Phase;
  session: string;
  file: string;
  message: string;
};

type Command = {
  action: Action;
  session: string;
  deadline: number;
  accepted?: boolean;
};

function record(value: unknown): Record<string, unknown> | undefined {
  return typeof value === "object" && value !== null
    ? (value as Record<string, unknown>)
    : undefined;
}

function text(value: unknown, limit = 512): string {
  return typeof value === "string" ? value.slice(0, limit).trim() : "";
}

export function parseRecorderStatus(message: unknown): Status | undefined {
  const diagnostics = record(message)?.status;
  if (!Array.isArray(diagnostics)) {
    return undefined;
  }
  for (const item of diagnostics) {
    const diagnostic = record(item);
    if (diagnostic?.name !== "utxr_recorder" || !Array.isArray(diagnostic.values)) {
      continue;
    }
    const values = new Map<string, string>();
    for (const entry of diagnostic.values) {
      const pair = record(entry);
      if (pair?.key === "state" || pair?.key === "session_id" || pair?.key === "file_path") {
        if (typeof pair.value !== "string" || values.has(pair.key)) {
          return undefined;
        }
        values.set(pair.key, pair.value);
      }
    }
    const phase = STATES.find((state) => state === values.get("state"));
    const session = text(values.get("session_id"), 256);
    const file = text(values.get("file_path"), 2048);
    if (!phase || (phase !== "idle" && phase !== "error" && !session) ||
        (phase === "completed" && !file)) {
      return undefined;
    }
    return { phase, session, file, message: text(diagnostic.message) };
  }
  return undefined;
}

export function parseTrackingFlags(message: unknown): number | undefined {
  const flags = record(message)?.data;
  return typeof flags === "number" && Number.isInteger(flags) && flags >= 0 && flags <= 0xffff_ffff
    ? flags
    : undefined;
}

export class Recorder {
  private latest?: { status: Status; received: number };
  private command?: Command;
  private waitingForStatus = false;
  private feedback = "";

  reset(): void {
    this.latest = undefined;
    this.command = undefined;
    this.waitingForStatus = false;
    this.feedback = "";
  }

  update(status: Status, now: number): void {
    this.expireCommand(now);
    this.latest = { status, received: now };
    this.waitingForStatus = false;
    const command = this.command;
    if (!command) {
      return;
    }
    const sameSession = status.session === command.session;
    const applies = command.action === "start" ? !sameSession && status.session !== "" : sameSession;
    if (applies) {
      const expected = command.action === "start" ? "recording" : "completed";
      if (status.phase === expected || status.phase === "error") {
        this.command = undefined;
        this.feedback = "";
      }
    }
  }

  begin(action: Action, live: boolean, now: number): Command | undefined {
    this.expireCommand(now);
    if (!this.allowed(action, live, now)) {
      return undefined;
    }
    const command = { action, session: this.latest?.status.session ?? "", deadline: now + COMMAND_TIMEOUT_MS };
    this.command = command;
    this.feedback = "";
    return command;
  }

  reply(command: Command, response: unknown, now: number): void {
    this.expireCommand(now);
    if (this.command !== command) {
      return;
    }
    const result = record(response);
    if (result?.success === true) {
      command.accepted = true;
    } else if (result?.success === false) {
      this.command = undefined;
      this.feedback = text(result.message) || "The recorder rejected the request.";
    } else {
      this.failed(command, "Invalid recorder response. Waiting for a fresh status.", now);
    }
  }

  failed(command: Command, message: string, now: number): void {
    this.expireCommand(now);
    if (this.command === command) {
      this.command = undefined;
      this.waitingForStatus = true;
      this.feedback = text(message);
    }
  }

  view(live: boolean, now: number) {
    this.expireCommand(now);
    const expired = this.stale(live, now);
    const status = this.latest?.status;
    const pending = this.command;
    const nextDeadline = Math.min(
      pending?.deadline ?? Infinity,
      live && this.latest && !expired ? this.latest.received + STATUS_MAX_AGE_MS : Infinity,
    );

    let detail = this.feedback || status?.message || "";
    if (pending) {
      detail = pending.accepted ? "Waiting for recorder confirmation…" : "Sending recording request…";
    } else if (!detail && expired) {
      detail = "Waiting for a fresh recorder status.";
    }
    return {
      label: status ? `${status.phase}${expired ? " (stale)" : ""}` : "Waiting for recorder status",
      session: status?.session ?? "",
      file: status?.phase === "completed" ? status.file : "",
      detail,
      canStart: this.allowed("start", live, now),
      canStop: this.allowed("stop", live, now),
      nextDeadline,
    };
  }

  private stale(live: boolean, now: number): boolean {
    return live && this.latest !== undefined && now - this.latest.received >= STATUS_MAX_AGE_MS;
  }

  private allowed(action: Action, live: boolean, now: number): boolean {
    if (!live || this.command || this.waitingForStatus || this.stale(live, now)) {
      return false;
    }
    const phase = this.latest?.status.phase;
    return action === "start" ? phase === "idle" || phase === "completed" || phase === "error" : phase === "recording";
  }

  private expireCommand(now: number): void {
    if (this.command && now >= this.command.deadline) {
      this.command = undefined;
      this.waitingForStatus = true;
      this.feedback = "Recorder confirmation timed out. Check its status before retrying.";
    }
  }
}
