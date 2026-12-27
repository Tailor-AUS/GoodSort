import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { TRACKED_EVENTS } from "./analytics.ts";

const ROOT = new URL("..", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");

function read(rel: string): string {
  return fs.readFileSync(path.join(ROOT, rel), "utf8");
}

describe("Pass 47 — Uber on-demand opt-in pickup, 3 km proximity clustering, and live Runner demand feed", () => {
  it("keeps pickup_requested and pickup_cancelled synchronized across client TRACKED_EVENTS and server allowlist", () => {
    assert.ok(TRACKED_EVENTS.includes("pickup_requested"), "pickup_requested must be in TRACKED_EVENTS");
    assert.ok(TRACKED_EVENTS.includes("pickup_cancelled"), "pickup_cancelled must be in TRACKED_EVENTS");

    const programSrc = read("src/GoodSort.Api/Program.cs");
    assert.match(programSrc, /"pickup_requested"/);
    assert.match(programSrc, /"pickup_cancelled"/);
  });

  it("wires PickupRequestCard on both /sort (WaitlistHome) and /household without hiding behind admin collecting gate", () => {
    const card = read("app/components/shared/pickup-request-card.tsx");
    assert.match(card, /role="switch"/);
    assert.match(card, /\/api\/households\/\$\{householdId\}\/bin-out/);
    assert.match(card, /Request pickup when ready/);
    assert.match(card, /Pickup requested ✓/);
    assert.match(card, /No weekly bin schedule/);

    const waitlistHome = read("app/sort/components/waitlist-home.tsx");
    assert.match(waitlistHome, /<PickupRequestCard/);
    assert.match(waitlistHome, /onBinOutChange/);

    const sortPage = read("app/sort/page.tsx");
    assert.match(sortPage, /onBinOutChange=/);

    const household = read("app/household/page.tsx");
    assert.match(household, /<PickupRequestCard/);
    assert.doesNotMatch(household, /Bag out sorted containers\?/);
  });

  it("shows live Brisbane demand, dynamic 2c-4c surge band, and on-demand copy on /runner/signup", () => {
    const signup = read("app/(runner)/runner/signup/page.tsx");
    assert.match(signup, /\/api\/marketplace\/overview/);
    assert.match(signup, /Drive on demand/);
    assert.match(signup, /No fixed shifts or weekly bin schedules/);
    assert.match(signup, /Dynamic Runner Pay/);
    assert.match(signup, /Open runs/);
    assert.match(signup, /Opted-in homes/);
    assert.match(signup, /Runners online/);
  });

  it("replaces weekly bin-day framing on /onboard and /admin/pickups with pure on-demand opt-in copy", () => {
    const onboard = read("app/(auth)/onboard/page.tsx");
    assert.match(onboard, /Opt in when you need pickup/);
    assert.match(onboard, /no weekly bin schedule/);

    const pickups = read("app/admin/pickups/page.tsx");
    assert.match(pickups, /On-demand pickup requests &amp; active runs/);
    assert.match(pickups, /label="Opted in"/);
  });
});
