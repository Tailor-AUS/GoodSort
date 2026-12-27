"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { ArrowLeft, AlertTriangle, CheckCircle, Truck, Mail, RefreshCw, Calculator, Copy, Check, MapPin } from "lucide-react";
import { apiUrl } from "@/lib/config";
import { claimRun } from "@/lib/marketplace-api";
import { buildCourierManifest, computeRunEconomics, type DispatchManifestStop } from "@/lib/dispatch-economics";

interface TomorrowPickups {
  tomorrowDayOfWeek: number;
  totalHouseholds: number;
  householdsWithBinOut: number;
  runsCovering: number;
  runsClaimed: number;
  householdsUncovered: number;
  rateCard?: {
    crpActive: boolean;
    coexRefundCents: number;
    coexGrossCents: number;
    sorterCents: number;
    runnerTargetCents: number;
  };
  depots?: Array<{ id: string; name: string; address: string; lat: number; lng: number }>;
  households: Array<{ id: string; name: string; address: string; pendingContainers: number; usesDivider: boolean; binIsOut: boolean; memberEmails: string[] }>;
  runs: Array<{
    id: string;
    status: string;
    areaName: string;
    estimatedContainers: number;
    actualContainers?: number;
    depotVerifiedContainers?: number | null;
    coexDocketRef?: string | null;
    perContainerCents: number;
    estimatedPayoutCents?: number;
    runnerName: string | null;
    runnerEmail: string | null;
    dropPointName?: string | null;
    dropPointAddress?: string | null;
    stops: number;
    stopDetails?: DispatchManifestStop[];
  }>;
}

const DAY_NAMES = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

export default function AdminPickupsPage() {
  const [data, setData] = useState<TomorrowPickups | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [triggering, setTriggering] = useState(false);
  const [generating, setGenerating] = useState(false);
  const [claimingRunId, setClaimingRunId] = useState<string | null>(null);
  const [publishingRunId, setPublishingRunId] = useState<string | null>(null);
  const [settlingRunId, setSettlingRunId] = useState<string | null>(null);
  const [docketCounts, setDocketCounts] = useState<Record<string, string>>({});
  const [docketRefs, setDocketRefs] = useState<Record<string, string>>({});
  const [triggerResult, setTriggerResult] = useState<string | null>(null);
  const [courierQuote, setCourierQuote] = useState("30");
  const [calcContainers, setCalcContainers] = useState("1000");
  const [copiedRunId, setCopiedRunId] = useState<string | null>(null);

  function reload() {
    setErr(null);
    const token = localStorage.getItem("goodsort_token");
    if (!token) { setErr("Please log in first."); return; }
    fetch(apiUrl("/api/admin/pickups/tomorrow"), { headers: { Authorization: `Bearer ${token}` } })
      .then((r) => {
        if (r.status === 401 || r.status === 403) {
          return Promise.reject("This login is not an admin. Set ADMIN_SEED_EMAIL on the API to your email and sign in once, or use the bootstrap secret.");
        }
        if (!r.ok) return Promise.reject(`HTTP ${r.status}`);
        return r.json();
      })
      .then(setData)
      .catch((e) => setErr(`Failed to load: ${e}`));
  }
  useEffect(reload, []);

  async function triggerReminders() {
    if (!confirm("Send pickup reminder emails right now (ignoring the 6pm time-gate)?")) return;
    const token = localStorage.getItem("goodsort_token");
    setTriggering(true);
    setTriggerResult(null);
    setErr(null);
    try {
      const res = await fetch(apiUrl("/api/admin/trigger-pickup-reminders"), {
        method: "POST", headers: { ...(token ? { Authorization: `Bearer ${token}` } : {}) },
      });
      const j = await res.json().catch(() => ({}));
      if (!res.ok) {
        setErr(j.error || `Reminder trigger failed (HTTP ${res.status})`);
        return;
      }
      setTriggerResult(`Sent: ${j.households} household email${j.households === 1 ? "" : "s"}, ${j.runners} runner email${j.runners === 1 ? "" : "s"}.`);
    } catch {
      setErr("Network error while triggering reminders.");
    } finally { setTriggering(false); }
  }

  async function generateRunsNow() {
    const token = localStorage.getItem("goodsort_token");
    setGenerating(true);
    setTriggerResult(null);
    setErr(null);
    try {
      const res = await fetch(apiUrl("/api/admin/marketplace/runs/generate"), {
        method: "POST",
        headers: { ...(token ? { Authorization: `Bearer ${token}` } : {}) },
      });
      const j = await res.json().catch(() => ({}));
      if (!res.ok) {
        setErr(j.error || `Run generation failed (HTTP ${res.status})`);
        return;
      }
      setTriggerResult(
        j.acquiredLease === false
          ? "Another run-generation pass is currently in progress. Refresh in a few seconds."
          : "Run generation complete — refreshed active & pilot runs."
      );
      reload();
    } catch {
      setErr("Network error while generating runs.");
    } finally {
      setGenerating(false);
    }
  }

  async function handleClaimRun(runId: string) {
    setClaimingRunId(runId);
    setTriggerResult(null);
    setErr(null);
    try {
      const claimed = await claimRun(runId);
      if (!claimed) {
        setErr("Could not claim run. Register this account as a Runner at /runner/signup first, or click Publish to marketplace so a recruited Runner can claim it.");
        return;
      }
      setTriggerResult(`Claimed run for ${claimed.areaName}. Open /runner to collect or click Trigger reminders now.`);
      reload();
    } finally {
      setClaimingRunId(null);
    }
  }

  async function handlePublishRun(runId: string) {
    const token = localStorage.getItem("goodsort_token");
    setPublishingRunId(runId);
    setTriggerResult(null);
    setErr(null);
    try {
      const res = await fetch(apiUrl(`/api/admin/marketplace/runs/${runId}/publish`), {
        method: "POST",
        headers: { ...(token ? { Authorization: `Bearer ${token}` } : {}) },
      });
      const j = await res.json().catch(() => ({}));
      if (!res.ok) {
        setErr(j.error || `Publish failed (HTTP ${res.status})`);
        return;
      }
      setTriggerResult("Published pilot run to the Runner marketplace (/runner).");
      reload();
    } catch {
      setErr("Network error while publishing run.");
    } finally {
      setPublishingRunId(null);
    }
  }

  async function handleSettleRun(r: TomorrowPickups["runs"][number]) {
    const token = localStorage.getItem("goodsort_token");
    const defaultCount = r.depotVerifiedContainers ?? r.actualContainers ?? r.estimatedContainers;
    const rawCount = docketCounts[r.id] ?? String(defaultCount);
    const parsedCount = Number.parseInt(rawCount, 10);
    if (!Number.isFinite(parsedCount) || parsedCount < 0) {
      setErr("Enter a valid non-negative depot verified container count.");
      return;
    }
    const docket = (docketRefs[r.id] ?? r.coexDocketRef ?? "").trim();
    setSettlingRunId(r.id);
    setTriggerResult(null);
    setErr(null);
    try {
      const res = await fetch(apiUrl(`/api/marketplace/runs/${r.id}/settle`), {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          ...(token ? { Authorization: `Bearer ${token}` } : {}),
        },
        body: JSON.stringify({
          depotVerifiedContainers: parsedCount,
          coexDocketRef: docket || undefined,
        }),
      });
      const j = await res.json().catch(() => ({}));
      if (!res.ok) {
        setErr(j.error || `Settle failed (HTTP ${res.status})`);
        return;
      }
      setTriggerResult(`Settled ${r.areaName}: ${j.actualContainers} verified containers · $${((j.actualPayoutCents ?? 0) / 100).toFixed(2)} Runner · $${((j.householdPayoutCents ?? 0) / 100).toFixed(2)} Households.`);
      reload();
    } catch {
      setErr("Network error while settling run.");
    } finally {
      setSettlingRunId(null);
    }
  }

  async function handleCopyManifest(r: TomorrowPickups["runs"][number]) {
    setErr(null);
    const text = buildCourierManifest(r);
    try {
      if (!navigator.clipboard?.writeText) throw new Error("Clipboard unavailable");
      await navigator.clipboard.writeText(text);
      setCopiedRunId(r.id);
      setTriggerResult(`Copied courier / Uber Direct manifest for ${r.areaName} (${r.stops} stop${r.stops === 1 ? "" : "s"}).`);
      setTimeout(() => setCopiedRunId((prev) => (prev === r.id ? null : prev)), 2500);
    } catch {
      setErr("Clipboard blocked by browser — allow clipboard access to copy the dispatch manifest.");
    }
  }

  const parsedCourier = Number.parseFloat(courierQuote);
  const parsedContainers = Number.parseInt(calcContainers, 10);
  const econ = computeRunEconomics({
    containers: Number.isFinite(parsedContainers) ? parsedContainers : 0,
    courierDollars: Number.isFinite(parsedCourier) ? parsedCourier : 0,
    sorterCents: data?.rateCard?.sorterCents ?? 8,
    coexRefundCents: data?.rateCard?.coexRefundCents ?? 10,
    coexGrossCents: data?.rateCard?.coexGrossCents ?? 18.04,
  });

  return (
    <div className="min-h-dvh bg-slate-50">
      <div className="max-w-4xl mx-auto px-6 py-6">
        <div className="flex flex-wrap items-center justify-between gap-2 mb-4">
          <Link href="/admin" className="inline-flex items-center gap-1 text-[13px] text-slate-500">
            <ArrowLeft className="w-4 h-4" /> Back to admin
          </Link>
          <Link href="/admin/runners" className="inline-flex items-center gap-1 text-[13px] font-semibold text-emerald-700 hover:text-emerald-900">
            Runners &amp; Dispatch →
          </Link>
        </div>
        <div className="flex flex-wrap items-center justify-between gap-2 mb-1">
          <h1 className="text-2xl font-display font-extrabold text-slate-900">Pickups &amp; pilot runs</h1>
          <div className="flex flex-wrap items-center gap-2">
            <button type="button" onClick={generateRunsNow} disabled={generating}
              className="text-[12px] bg-emerald-700 hover:bg-emerald-800 text-white font-semibold px-3 py-1.5 rounded-lg flex items-center gap-1.5 disabled:opacity-50">
              <RefreshCw className={`w-3.5 h-3.5 ${generating ? "animate-spin" : ""}`} /> {generating ? "Generating..." : "Generate runs now"}
            </button>
            <button type="button" onClick={triggerReminders} disabled={triggering}
              className="text-[12px] bg-slate-900 text-white font-semibold px-3 py-1.5 rounded-lg flex items-center gap-1.5 disabled:opacity-50">
              <Mail className="w-3.5 h-3.5" /> {triggering ? "Sending..." : "Trigger reminders now"}
            </button>
          </div>
        </div>
        {data && <p className="text-[13px] text-slate-500 mb-6">{DAY_NAMES[data.tomorrowDayOfWeek] ?? "Unknown"} tomorrow + active kerbside/pilot runs · {data.totalHouseholds} household{data.totalHouseholds === 1 ? "" : "s"}</p>}
        {triggerResult && <div className="bg-green-50 border border-green-200 rounded-lg p-3 text-[13px] text-green-700 mb-4">{triggerResult}</div>}
        {err && <div className="bg-red-50 border border-red-200 rounded-lg p-3 text-[13px] text-red-700 mb-4">{err}</div>}

        {data && (
          <>
            {/* Summary */}
            <div className="grid grid-cols-4 gap-3 mb-6">
              <Stat label="Households" value={data.totalHouseholds} />
              <Stat label="Bags out" value={data.householdsWithBinOut} good={data.totalHouseholds > 0 && data.householdsWithBinOut === data.totalHouseholds} />
              <Stat label="Runs claimed" value={`${data.runsClaimed}/${data.runsCovering}`} good={data.runsClaimed === data.runsCovering && data.runsCovering > 0} />
              <Stat label="Uncovered" value={data.householdsUncovered} bad={data.householdsUncovered > 0} />
            </div>

            {data.householdsUncovered > 0 && (
              <div className="bg-amber-50 border border-amber-200 rounded-xl p-4 mb-6 flex items-start gap-3">
                <AlertTriangle className="w-5 h-5 text-amber-600 shrink-0 mt-0.5" />
                <p className="text-[13px] text-amber-900"><b>{data.householdsUncovered}</b> household{data.householdsUncovered === 1 ? "" : "s"} with no runner claimed. Generate or claim the run below, or dispatch a collector.</p>
              </div>
            )}

            {/* Courier / Uber Direct Unit-Economics & Seeded COEX Depots */}
            <div className="bg-white rounded-xl border border-slate-200 p-4 mb-6 space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <Calculator className="w-4 h-4 text-emerald-700" />
                  <h2 className="text-[13px] font-bold text-slate-900">Courier / Uber Direct Break-Even &amp; Depot Economics</h2>
                </div>
                <span className="text-[11px] font-semibold text-slate-500">
                  Sorter credit: {data.rateCard?.sorterCents ?? 8}¢/can · {data.rateCard?.crpActive ? "CRP Active (18.04¢)" : "Pre-CRP (10¢ refund)"}
                </span>
              </div>

              <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
                <div>
                  <label htmlFor="pickup-econ-containers" className="block text-[11px] font-semibold text-slate-600 mb-1">
                    Run volume (containers)
                  </label>
                  <div className="flex flex-wrap items-center gap-2">
                    <input
                      id="pickup-econ-containers"
                      type="number"
                      min={0}
                      step={50}
                      value={calcContainers}
                      onChange={(e) => setCalcContainers(e.target.value)}
                      className="w-28 border border-slate-300 rounded-lg px-2.5 py-1.5 text-base text-slate-900 bg-white"
                    />
                    <div className="flex flex-wrap gap-1">
                      {[500, 1000, 1500, 2000].map((preset) => (
                        <button
                          key={preset}
                          type="button"
                          onClick={() => setCalcContainers(String(preset))}
                          className={`px-2 py-1 rounded-md text-[11px] font-semibold border ${
                            calcContainers === String(preset)
                              ? "bg-slate-900 text-white border-slate-900"
                              : "bg-slate-50 text-slate-700 border-slate-200 hover:bg-slate-100"
                          }`}
                        >
                          {preset.toLocaleString()}
                        </button>
                      ))}
                    </div>
                  </div>
                </div>
                <div>
                  <label htmlFor="pickup-econ-courier" className="block text-[11px] font-semibold text-slate-600 mb-1">
                    Courier / Uber Direct cost ($ AUD)
                  </label>
                  <input
                    id="pickup-econ-courier"
                    type="number"
                    min={0}
                    step={5}
                    value={courierQuote}
                    onChange={(e) => setCourierQuote(e.target.value)}
                    className="w-32 border border-slate-300 rounded-lg px-2.5 py-1.5 text-base text-slate-900 bg-white"
                  />
                  <span className="ml-2 text-[12px] text-slate-500">
                    ~{econ.estimatedBags} bag{econ.estimatedBags === 1 ? "" : "s"} (~125 cans/bag)
                  </span>
                </div>
              </div>

              <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 text-[12px]">
                <div className={`rounded-lg border p-3 ${econ.preCrpNetDollars >= 0 ? "bg-emerald-50/70 border-emerald-200" : "bg-amber-50/70 border-amber-200"}`}>
                  <p className="font-bold text-slate-900">Pre-CRP (10¢ refund − {data.rateCard?.sorterCents ?? 8}¢ = {econ.preCrpMarginPerCanCents}¢/can)</p>
                  <p className="text-slate-700 mt-0.5 tabular-nums">
                    Net after ${econ.courierDollars.toFixed(0)} courier:{" "}
                    <strong className={econ.preCrpNetDollars >= 0 ? "text-emerald-800" : "text-amber-800"}>
                      {econ.preCrpNetDollars >= 0 ? `+$${econ.preCrpNetDollars.toFixed(2)}` : `-$${Math.abs(econ.preCrpNetDollars).toFixed(2)}`}
                    </strong>
                    {econ.preCrpBreakEvenContainers !== null && ` · Break-even: ${econ.preCrpBreakEvenContainers.toLocaleString()} cans`}
                  </p>
                </div>
                <div className={`rounded-lg border p-3 ${econ.crpNetDollars >= 0 ? "bg-emerald-50/70 border-emerald-200" : "bg-amber-50/70 border-amber-200"}`}>
                  <p className="font-bold text-slate-900">With CRP (18.04¢ − {data.rateCard?.sorterCents ?? 8}¢ = {econ.crpMarginPerCanCents}¢/can)</p>
                  <p className="text-slate-700 mt-0.5 tabular-nums">
                    Net after ${econ.courierDollars.toFixed(0)} courier:{" "}
                    <strong className={econ.crpNetDollars >= 0 ? "text-emerald-800" : "text-amber-800"}>
                      {econ.crpNetDollars >= 0 ? `+$${econ.crpNetDollars.toFixed(2)}` : `-$${Math.abs(econ.crpNetDollars).toFixed(2)}`}
                    </strong>
                    {econ.crpBreakEvenContainers !== null && ` · Break-even: ${econ.crpBreakEvenContainers.toLocaleString()} cans`}
                  </p>
                </div>
              </div>

              {data.depots && data.depots.length > 0 && (
                <div className="pt-2 border-t border-slate-100">
                  <p className="text-[11px] font-bold uppercase tracking-wider text-slate-400 mb-1.5 flex items-center gap-1">
                    <MapPin className="w-3.5 h-3.5 text-emerald-600" /> Seeded Southside COEX Drop-Off Depots
                  </p>
                  <div className="flex flex-wrap gap-2">
                    {data.depots.map((d) => (
                      <div key={d.id} className="rounded-lg bg-slate-50 border border-slate-200 px-3 py-1.5 text-[11px]">
                        <span className="font-bold text-slate-800">{d.name}</span>
                        <span className="text-slate-500"> · {d.address}</span>
                      </div>
                    ))}
                  </div>
                </div>
              )}
            </div>

            {/* Runs */}
            <div className="bg-white rounded-xl border border-slate-200 overflow-hidden mb-6">
              <div className="px-4 py-3 border-b border-slate-100 text-[13px] font-semibold text-slate-900 flex items-center gap-2">
                <Truck className="w-4 h-4 text-slate-500" /> Runs ({data.runs.length})
              </div>
              {data.runs.length === 0 ? (
                <p className="p-6 text-[13px] text-slate-400">No active runs yet. Enable collecting on /admin/waitlist, then click Generate runs now.</p>
              ) : (
                <div className="divide-y divide-slate-100">
                  {data.runs.map(r => {
                    const payoutCents = r.estimatedPayoutCents ?? (r.perContainerCents * r.estimatedContainers);
                    const estBags = r.estimatedContainers > 0 ? Math.ceil(r.estimatedContainers / 125) : 0;
                    const unclaimed = r.status === "available" || r.status === "below_threshold";
                    return (
                      <div key={r.id} className="px-4 py-3 space-y-2">
                        <div className="flex flex-wrap items-center justify-between gap-3">
                          <div className="min-w-0">
                            <p className="text-[13px] font-medium text-slate-900">
                              {r.areaName} · {r.stops} stop{r.stops === 1 ? "" : "s"} · ~{r.estimatedContainers} ctr (~{estBags} bag{estBags === 1 ? "" : "s"})
                            </p>
                            <p className="text-[11px] text-slate-400">
                              {r.runnerName ? `Claimed by ${r.runnerName} (${r.runnerEmail})` : "Unclaimed"} · ${(payoutCents / 100).toFixed(2)} est. payout
                              {r.dropPointName ? ` · Drop-off: ${r.dropPointName}` : ""}
                            </p>
                          </div>
                          <div className="flex flex-wrap items-center gap-2 shrink-0">
                            <button
                              type="button"
                              onClick={() => handleCopyManifest(r)}
                              className="text-[11px] bg-slate-100 hover:bg-slate-200 text-slate-800 font-semibold px-2.5 py-1 rounded-lg inline-flex items-center gap-1"
                            >
                              {copiedRunId === r.id ? <Check className="w-3 h-3 text-emerald-700" /> : <Copy className="w-3 h-3" />}
                              {copiedRunId === r.id ? "Copied" : "Copy manifest"}
                            </button>
                            {r.status === "below_threshold" && (
                              <button
                                type="button"
                                onClick={() => handlePublishRun(r.id)}
                                disabled={publishingRunId === r.id}
                                className="text-[11px] bg-violet-600 hover:bg-violet-700 text-white font-semibold px-2.5 py-1 rounded-lg disabled:opacity-50"
                              >
                                {publishingRunId === r.id ? "Publishing…" : "Publish to marketplace"}
                              </button>
                            )}
                            {unclaimed ? (
                              <button
                                type="button"
                                onClick={() => handleClaimRun(r.id)}
                                disabled={claimingRunId === r.id}
                                className="text-[11px] bg-emerald-600 hover:bg-emerald-700 text-white font-semibold px-2.5 py-1 rounded-lg disabled:opacity-50"
                              >
                                {claimingRunId === r.id ? "Claiming…" : "Claim run"}
                              </button>
                            ) : r.status !== "completed" ? (
                              <Link
                                href="/runner"
                                className="text-[11px] bg-blue-50 hover:bg-blue-100 text-blue-700 font-semibold px-2.5 py-1 rounded-lg"
                              >
                                Open in Runner →
                              </Link>
                            ) : null}
                            <span className={`text-[11px] font-semibold rounded-full px-2 py-0.5 ${r.status === "claimed" ? "bg-blue-100 text-blue-700" : r.status === "in_progress" || r.status === "delivering" ? "bg-green-100 text-green-700" : r.status === "completed" ? "bg-emerald-100 text-emerald-800" : r.status === "below_threshold" ? "bg-amber-100 text-amber-800" : "bg-slate-100 text-slate-700"}`}>{r.status}</span>
                          </div>
                        </div>
                        {r.status === "completed" && (
                          <div className="bg-emerald-50/70 border border-emerald-200 rounded-lg p-2.5 flex flex-wrap items-center gap-2">
                            <span className="text-[11px] font-semibold text-emerald-900">Verify depot docket:</span>
                            <input
                              type="number"
                              min={0}
                              aria-label="Depot verified container count"
                              value={docketCounts[r.id] ?? String(r.depotVerifiedContainers ?? r.actualContainers ?? r.estimatedContainers)}
                              onChange={(e) => setDocketCounts((prev) => ({ ...prev, [r.id]: e.target.value }))}
                              className="w-24 border border-emerald-300 rounded px-2 py-1 text-[12px] bg-white text-slate-900"
                            />
                            <input
                              type="text"
                              aria-label="COEX docket reference"
                              placeholder="Docket ref (e.g. COEX-101)"
                              value={docketRefs[r.id] ?? (r.coexDocketRef ?? "")}
                              onChange={(e) => setDocketRefs((prev) => ({ ...prev, [r.id]: e.target.value }))}
                              className="flex-1 min-w-[140px] border border-emerald-300 rounded px-2 py-1 text-[12px] bg-white text-slate-900"
                            />
                            <button
                              type="button"
                              onClick={() => handleSettleRun(r)}
                              disabled={settlingRunId === r.id}
                              className="text-[11px] bg-emerald-700 hover:bg-emerald-800 text-white font-bold px-3 py-1.5 rounded-lg disabled:opacity-50"
                            >
                              {settlingRunId === r.id ? "Settling…" : "Verify & Settle"}
                            </button>
                          </div>
                        )}
                      </div>
                    );
                  })}
                </div>
              )}
            </div>

            {/* Households */}
            <div className="bg-white rounded-xl border border-slate-200 overflow-hidden">
              <div className="px-4 py-3 border-b border-slate-100 text-[13px] font-semibold text-slate-900">Households</div>
              {data.households.length === 0 ? (
                <p className="p-6 text-[13px] text-slate-400">No active collecting households yet.</p>
              ) : (
                <div className="divide-y divide-slate-100">
                  {data.households.map(h => (
                    <div key={h.id} className="px-4 py-3 flex items-center justify-between">
                      <div className="min-w-0 flex-1">
                        <p className="text-[13px] font-medium text-slate-900 truncate">{h.name}</p>
                        <p className="text-[11px] text-slate-400 truncate">{h.address}</p>
                      </div>
                      <div className="flex items-center gap-3 shrink-0">
                        <span className="text-[12px] text-slate-500">{h.pendingContainers} containers</span>
                        {h.binIsOut ? (
                          <span className="inline-flex items-center gap-1 text-[11px] font-semibold text-green-700">
                            <CheckCircle className="w-4 h-4 text-green-500" /> bags out
                          </span>
                        ) : (
                          <span className="text-[11px] text-slate-400">at home</span>
                        )}
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </div>
          </>
        )}
      </div>
    </div>
  );
}

function Stat({ label, value, good, bad }: { label: string; value: number | string; good?: boolean; bad?: boolean }) {
  return (
    <div className={`bg-white rounded-xl border p-4 ${good ? "border-green-300" : bad ? "border-red-300" : "border-slate-200"}`}>
      <p className={`text-2xl font-display font-extrabold ${good ? "text-green-600" : bad ? "text-red-600" : "text-slate-900"}`}>{value}</p>
      <p className="text-[11px] text-slate-400 uppercase tracking-wider">{label}</p>
    </div>
  );
}
