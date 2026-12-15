import assert from "node:assert/strict";
import { test } from "node:test";

import { parseRecorderStatus, parseTrackingFlags, Recorder } from "../src/recording.mts";

function diagnostic(phase, session = "", file = "") {
  return { status: [{ name: "utxr_recorder", message: "", values: [
    { key: "state", value: phase },
    { key: "session_id", value: session },
    { key: "file_path", value: file },
  ] }] };
}

function status(phase, session, file) {
  const parsed = parseRecorderStatus(diagnostic(phase, session, file));
  assert.ok(parsed);
  return parsed;
}

test("parsers accept standard messages and reject malformed or incomplete status", () => {
  assert.equal(parseTrackingFlags({ data: 0 }), 0);
  assert.equal(parseTrackingFlags({ data: 0xffff_ffff }), 0xffff_ffff);
  for (const value of [null, {}, { data: -1 }, { data: "3" }, { data: 3.5 }, { data: 0x1_0000_0000 }]) {
    assert.equal(parseTrackingFlags(value), undefined);
  }
  assert.equal(parseRecorderStatus(undefined), undefined);
  assert.equal(parseRecorderStatus(diagnostic("unknown")), undefined);
  assert.equal(parseRecorderStatus(diagnostic("recording")), undefined);
  assert.equal(parseRecorderStatus(diagnostic("completed", "session")), undefined);
  const duplicate = diagnostic("idle");
  duplicate.status[0].values.push({ key: "state", value: "recording" });
  assert.equal(parseRecorderStatus(duplicate), undefined);
  assert.equal(status("completed", "first", "D:/mcap/first.mcap").file, "D:/mcap/first.mcap");
});

test("a service acknowledgement waits for recorder state, and rapid clicks do not duplicate requests", () => {
  const recorder = new Recorder();
  assert.equal(recorder.begin("start", true, 0), undefined);
  recorder.update(status("idle"), 1);
  assert.equal(recorder.begin("start", false, 1), undefined);
  const start = recorder.begin("start", true, 2);
  assert.ok(start);
  assert.equal(recorder.begin("start", true, 3), undefined);
  recorder.reply(start, { success: true, message: "accepted" }, 4);
  assert.match(recorder.view(true, 4).detail, /confirmation/);
  recorder.update(status("recording", "first"), 5);
  assert.equal(recorder.view(true, 5).canStop, true);

  const stop = recorder.begin("stop", true, 6);
  assert.ok(stop);
  recorder.update(status("stopping", "first"), 7);
  assert.equal(recorder.view(true, 7).canStart, false);
  recorder.update(status("completed", "first", "first.mcap"), 8);
  recorder.failed(stop, "Obsolete service response", 9);
  const view = recorder.view(true, 9);
  assert.equal(view.file, "first.mcap");
  assert.equal(view.detail, "");
  assert.equal(view.canStart, true);
});

test("stale live status is read-only, replay keeps historical state, and a timeout waits for a new sample", () => {
  const recorder = new Recorder();
  recorder.update(status("idle"), 0);
  assert.equal(recorder.view(true, 4_999).canStart, true);
  assert.equal(recorder.view(true, 5_000).canStart, false);
  assert.equal(recorder.view(true, 5_000).label, "idle (stale)");
  assert.equal(recorder.view(false, 5_000).label, "idle");

  recorder.update(status("idle"), 6_000);
  const command = recorder.begin("start", true, 6_001);
  assert.ok(command);
  recorder.update(status("idle"), 21_000);
  assert.equal(recorder.view(true, 21_001).canStart, false);
  assert.match(recorder.view(true, 21_001).detail, /timed out/i);
  recorder.reply(command, { success: true }, 21_002);
  assert.equal(recorder.view(true, 21_002).canStop, false);
  recorder.update(status("idle"), 21_003);
  assert.equal(recorder.view(true, 21_003).canStart, true);
});

test("rejects wrong-session confirmation, recovers from malformed replies, and resets pending work on source change", () => {
  const recorder = new Recorder();
  recorder.update(status("recording", "second"), 10);
  const stop = recorder.begin("stop", true, 11);
  assert.ok(stop);
  recorder.update(status("completed", "first", "first.mcap"), 12);
  assert.equal(recorder.view(true, 12).canStart, false);
  recorder.reply(stop, "bad response", 13);
  assert.match(recorder.view(true, 13).detail, /Invalid recorder response/);
  assert.equal(recorder.view(true, 13).canStart, false);
  recorder.update(status("idle"), 14);
  const start = recorder.begin("start", true, 15);
  assert.ok(start);
  recorder.reset();
  recorder.reply(start, { success: false, message: "old source" }, 16);
  assert.equal(recorder.view(true, 16).detail, "");
  assert.equal(recorder.view(true, 16).canStart, false);
});
