"use client";

import { useState } from "react";
import { Truck } from "lucide-react";
import { apiUrl, authHeaders } from "@/lib/config";
import { track } from "@/lib/analytics";

interface PickupClusterFeedback {
  nearbyOptedInHouseholds: number;
  nearbyOptedInContainers: number;
  targetContainers: number;
  estimatedRunPayoutCents: number;
  minPayoutCents: number;
  runReady: boolean;
  dispatchTriggered: boolean;
}

interface PickupRequestCardProps {
  householdId: string;
  suburb?: string | null;
  binIsOut: boolean;
  adminStaged?: boolean;
  pendingContainers?: number;
  onChange: (nextOut: boolean) => void;
}

/**
 * Pure on-demand Uber-style pickup opt-in ("Request Pickup" when your bags are full).
 * Replaces fixed weekly council bin schedules: opted-in homes within 3 km pool
 * automatically into a Runner job once combined payout crosses the dispatch floor.
 */
export function PickupRequestCard({
  householdId,
  suburb,
  binIsOut,
  adminStaged = false,
  pendingContainers = 0,
  onChange,
}: PickupRequestCardProps) {
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<PickupClusterFeedback | null>(null);
  const pickupRequested = binIsOut || adminStaged;

  async function toggleOptIn() {
    if (saving) return;
    setSaving(true);
    setError(null);
    const next = !pickupRequested;
    try {
      const res = await fetch(apiUrl(`/api/households/${householdId}/bin-out`), {
        method: "POST",
        headers: authHeaders(),
        body: JSON.stringify({ out: next }),
      });
      if (!res.ok) {
        const body = await res.json().catch(() => ({} as { error?: string }));
        setError(typeof body.error === "string" && body.error ? body.error : "Could not update pickup request.");
        return;
      }
      const data = await res.json().catch(() => null);
      onChange(next);
      track(next ? "pickup_requested" : "pickup_cancelled", { suburb: suburb ?? null });
      if (next && data && typeof data.nearbyOptedInContainers === "number") {
        setFeedback({
          nearbyOptedInHouseholds: data.nearbyOptedInHouseholds ?? 1,
          nearbyOptedInContainers: data.nearbyOptedInContainers ?? 0,
          targetContainers: data.targetContainers ?? 1000,
          estimatedRunPayoutCents: data.estimatedRunPayoutCents ?? 0,
          minPayoutCents: data.minPayoutCents ?? 2000,
          runReady: !!data.runReady,
          dispatchTriggered: !!data.dispatchTriggered,
        });
      } else if (!next) {
        setFeedback(null);
      }
    } catch {
      setError("Network error — check your connection and try again.");
    } finally {
      setSaving(false);
    }
  }

  let subtitle: string;
  if (pickupRequested) {
    if (adminStaged && !binIsOut) {
      subtitle = "Scheduled on a pilot Runner run — leave QR-tagged sorted bags at your kerb, or tap to cancel.";
    } else if (feedback?.runReady) {
      subtitle = `${feedback.nearbyOptedInHouseholds} nearby home${feedback.nearbyOptedInHouseholds === 1 ? "" : "s"} opted in (${feedback.nearbyOptedInContainers.toLocaleString()} cans within 3 km) — queued for a local Runner. Tap to cancel.`;
    } else if (feedback) {
      subtitle = `${feedback.nearbyOptedInHouseholds} home${feedback.nearbyOptedInHouseholds === 1 ? "" : "s"} opted in within 3 km (${feedback.nearbyOptedInContainers.toLocaleString()} / ${feedback.targetContainers.toLocaleString()} cans toward next Runner run). Tap to cancel.`;
    } else {
      subtitle = "Pooling with opted-in homes within 3 km for the next local Runner. Tap if you bring bags back inside.";
    }
  } else if (pendingContainers > 0) {
    subtitle = "No weekly bin schedule — opt in whenever your sorted bags are full to join the next 3 km Runner run.";
  } else {
    subtitle = "Scan your containers first, then tap whenever your bags are full — no weekly bin day required.";
  }

  return (
    <div className="mb-4">
      <button
        type="button"
        role="switch"
        aria-checked={pickupRequested}
        onClick={toggleOptIn}
        disabled={saving}
        className={`w-full rounded-[24px] p-4 flex items-center justify-between gap-3 transition-all text-left disabled:opacity-70 ${
          pickupRequested ? "liquid-glass-emerald" : "liquid-glass"
        }`}
      >
        <div className="flex items-start gap-3 min-w-0">
          <div className={`h-10 w-10 rounded-xl flex items-center justify-center shrink-0 border ${
            pickupRequested
              ? "bg-emerald-400/30 border-emerald-200/50 text-emerald-100"
              : "bg-white/15 border-white/25 text-white"
          }`}>
            <Truck className="w-5 h-5" />
          </div>
          <div className="min-w-0">
            <p className="text-[14px] font-display font-bold text-white leading-tight">
              {saving
                ? "Updating pickup request…"
                : pickupRequested
                  ? "Pickup requested ✓"
                  : "Request pickup when ready"}
            </p>
            <p className="text-[12px] text-white/80 leading-snug mt-0.5">
              {subtitle}
            </p>
          </div>
        </div>
        <div
          aria-hidden="true"
          className={`w-12 h-6 rounded-full relative transition-colors shrink-0 ${
            pickupRequested ? "bg-emerald-400" : "bg-white/30"
          }`}
        >
          <div
            className={`w-5 h-5 rounded-full bg-white absolute top-0.5 shadow transition-transform ${
              pickupRequested ? "translate-x-6" : "translate-x-0.5"
            }`}
          />
        </div>
      </button>
      {error && (
        <p className="mt-1.5 px-3 text-[12px] font-medium text-amber-200">{error}</p>
      )}
    </div>
  );
}
