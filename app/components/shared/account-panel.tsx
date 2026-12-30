"use client";

import { useEffect, useId, useState } from "react";
import Link from "next/link";
import { X, Package, Leaf, Truck, Wallet, LogOut, CheckCircle, Users, Gift, Trash2, Car } from "lucide-react";
import { apiUrl, authHeaders, clearAuth, readStoredProfileId } from "@/lib/config";
import { formatCents, type User } from "@/lib/store";
import { inviteMessage, isCollecting, LIVE_VOLUME_THRESHOLD, sameSuburb, streetInviteUrl, streetStatsForViewer, titleSuburb, type GrowthSuburb, householdCountsTowardUnlock, canonicalSuburb } from "@/lib/brisbane";
import { InviteActions } from "@/app/components/shared/invite-actions";
import {
  PayoutFields,
  formatSavedPayoutLabel,
  validateClientPayout,
  type PayIdTypeChoice,
  type PayoutMethodChoice,
  type SavedPayoutSummary,
} from "@/app/components/shared/post-scan-setup";

interface AccountPanelProps {
  user: User;
  open: boolean;
  onClose: () => void;
  onRefresh?: () => void;
}

export function AccountPanel({ user, open, onClose, onRefresh }: AccountPanelProps) {
  const [binStatus, setBinStatus] = useState<string | null>(null);
  const [streetStats, setStreetStats] = useState<{ households: number; containers: number; needed: number; dayName: string | null; live?: boolean } | null>(null);
  const [householdMeta, setHouseholdMeta] = useState<{ suburb: string | null; binDay: number | null; building: boolean } | null>(null);
  const [savedPayout, setSavedPayout] = useState<SavedPayoutSummary | null>(null);
  const [cashedOutCents, setCashedOutCents] = useState(0);

  useEffect(() => {
    setCashedOutCents(0);
  }, [open, user.clearedCents]);

  useEffect(() => {
    if (!open) return;
    const prevHtmlOverflow = document.documentElement.style.overflow;
    const prevBodyOverflow = document.body.style.overflow;
    document.documentElement.style.overflow = "hidden";
    document.body.style.overflow = "hidden";
    return () => {
      document.documentElement.style.overflow = prevHtmlOverflow;
      document.body.style.overflow = prevBodyOverflow;
    };
  }, [open]);

  useEffect(() => {
    if (!open) return;
    const loadHouseholdStats = (hhId: string) => {
      Promise.all([
        fetch(apiUrl(`/api/households/${hhId}`), { headers: authHeaders() }).then((r) => (r.ok ? r.json() : null)),
        fetch(apiUrl("/api/growth/brisbane"), { cache: "no-store" }).then((r) => (r.ok ? r.json() : null)),
      ]).then(([hh, g]) => {
        if (hh?.binStatus) setBinStatus(hh.binStatus);
        setHouseholdMeta({
          suburb: hh?.suburb ?? null,
          binDay: hh?.councilCollectionDay ?? null,
          building: hh?.type === "unit_complex",
        });
        const match = g?.suburbs?.find((s: GrowthSuburb) => sameSuburb(s.suburb, hh?.suburb));
        const cluster = streetStatsForViewer(match, hh?.councilCollectionDay, householdCountsTowardUnlock(hh));
        setStreetStats({
          households: cluster.households,
          containers: cluster.containers,
          needed: cluster.needed,
          dayName: cluster.dayName,
          live: cluster.live,
        });
      }).catch(() => {});
    };

    let localHouseholdId = "";
    try {
      const profile = JSON.parse(localStorage.getItem("goodsort_profile") || "{}");
      if (typeof profile.householdId === "string" && profile.householdId) {
        localHouseholdId = profile.householdId;
        loadHouseholdStats(localHouseholdId);
      }
    } catch { /* ignore */ }

    fetch(apiUrl("/api/profiles/me/payout"), { headers: authHeaders() })
      .then((r) => (r.ok ? r.json() : null))
      .then((p) => {
        if (!p) return;
        setSavedPayout(p);
        if (!localHouseholdId && typeof p.householdId === "string" && p.householdId) {
          try {
            const prev = JSON.parse(localStorage.getItem("goodsort_profile") || "{}");
            localStorage.setItem("goodsort_profile", JSON.stringify({ ...prev, householdId: p.householdId }));
          } catch { /* ignore */ }
          loadHouseholdStats(p.householdId);
        }
      })
      .catch(() => {});
  }, [open, user.totalContainers, user.pendingCents]);

  if (!open) return null;

  const effectiveClearedCents = Math.max(0, user.clearedCents - cashedOutCents);
  const isStandaloneRunner =
    binStatus === null && (user.role === "driver" || user.role === "both" || effectiveClearedCents > 0);
  const waiting = !isStandaloneRunner && !isCollecting(binStatus);
  // Show email when name is default "New User" or "You"
  const displayName = (user.name === "New User" || user.name === "You")
    ? (() => { try { const p = JSON.parse(localStorage.getItem("goodsort_profile") || "{}"); return p.phone || p.email || user.name; } catch { return user.name; } })()
    : user.name;

  return (
    <div className="fixed inset-0 z-50 flex justify-end overflow-hidden">
      <div className="absolute inset-0 bg-slate-900/40 backdrop-blur-[2px] touch-none" onClick={onClose} />
      <div
        role="dialog"
        aria-modal="true"
        aria-label="Account"
        className="relative z-10 h-full w-[calc(100%-2.5rem)] max-w-[22rem] shrink-0 bg-white overflow-y-auto overflow-x-hidden overscroll-contain animate-slide-in-right border-l border-slate-200 shadow-2xl"
      >
        <div className="p-6 border-b border-slate-100/60" style={{ paddingTop: "max(1.5rem, env(safe-area-inset-top))" }}>
          <div className="flex justify-between items-start mb-6">
            <div>
              <p className="text-[12px] text-slate-400 font-semibold uppercase tracking-[0.12em]">Account</p>
              <h2 className="text-xl font-display font-extrabold text-slate-900 mt-1">{displayName}</h2>
            </div>
            <button type="button" onClick={onClose} aria-label="Close account panel" className="p-2.5 -mr-1 text-slate-400 hover:text-slate-600 transition-colors duration-200 min-w-[44px] min-h-[44px] flex items-center justify-center">
              <X className="w-5 h-5" />
            </button>
          </div>

          <div className="bg-slate-50 rounded-2xl p-4 border border-slate-200">
            <p className="text-[11px] text-slate-400 font-semibold uppercase tracking-[0.15em]">{waiting ? "Credits after collection" : "Available"}</p>
            <p className="text-3xl font-display font-extrabold text-slate-900 mt-1">{formatCents(effectiveClearedCents)}</p>
            {user.pendingCents > 0 && (
              <p className="text-green-600/60 text-sm font-medium mt-0.5">+ {formatCents(user.pendingCents)} pending</p>
            )}
          </div>
        </div>

        <div className="p-6 border-b border-slate-100">
          {waiting ? (
            <div className="grid grid-cols-3 gap-2">
              <StatCard icon={Package} label="Suburb scans" value={(streetStats?.containers ?? 0).toLocaleString()} />
              <StatCard icon={Gift} label="Your scans" value={user.totalContainers.toLocaleString()} />
              <StatCard icon={Users} label="Scanners" value={(streetStats?.households ?? 0).toString()} />
            </div>
          ) : (
            // "Routes" used to sit here, counting user.collections.length. That
            // is structurally always zero: getUserApi hardcodes collections to
            // an empty array, /api/profiles does not return them, and the live
            // marketplace settle never creates a Collection at all — only the
            // dead /api/routes settle does. So a runner who had completed
            // twenty collections was shown zero.
            //
            // Their real figures come from getRunnerEarnings on the runner
            // stats surface. Two true stats beat three with one invented.
            <div className="grid grid-cols-2 gap-2">
              <StatCard icon={Package} label="Scanned" value={user.totalContainers.toString()} />
              <StatCard icon={Leaf} label="CO2" value={`${user.totalCO2SavedKg.toFixed(1)}kg`} />
            </div>
          )}
        </div>

        <div className="p-6">
          {waiting ? (
            <p className="text-[13px] text-slate-500 mb-1">
              {householdMeta?.building
                ? "Scan for 10¢. Common-area pickups are phase 2 — invite nearby houses to grow your 3 km pool."
                : "Scan for 10¢. Tap Request Pickup when your bags are full — nearby opted-in homes within 3 km pool automatically for a local Runner."}
            </p>
          ) : (
            <>
          <p className="text-[11px] text-slate-400 font-semibold uppercase tracking-[0.15em] mb-3">
            {user.collections.length > 0 ? "Collections" : "Scans"} ({user.collections.length > 0 ? user.collections.length : user.scans.length})
          </p>

          {user.collections.length > 0 ? (
            <div className="space-y-0 max-h-64 overflow-y-auto">
              {user.collections.map((c) => (
                <div key={c.id} className="flex justify-between items-center py-2.5 border-b border-slate-50 last:border-0">
                  <div>
                    <p className="text-[13px] text-slate-700 font-medium">{c.stopCount} stops &middot; {c.totalContainers} containers</p>
                    <p className="text-[11px] text-slate-400">{new Date(c.timestamp).toLocaleString("en-AU", { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" })}</p>
                  </div>
                  <span className="inline-flex px-2 py-0.5 rounded-full text-[10px] font-bold border bg-green-100 text-green-700 border-green-200">
                    +{formatCents(c.earnedCents)}
                  </span>
                </div>
              ))}
            </div>
          ) : user.scans.length > 0 ? (
            <div className="space-y-0 max-h-64 overflow-y-auto">
              {user.scans.slice(0, 15).map((scan) => (
                <div key={scan.id} className="flex justify-between items-center py-2.5 border-b border-slate-50 last:border-0">
                  <div>
                    <p className="text-[13px] text-slate-700 font-medium">{scan.containerName}</p>
                    <p className="text-[11px] text-slate-400">{new Date(scan.timestamp).toLocaleString("en-AU", { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" })}</p>
                  </div>
                  <span className={`inline-flex px-2 py-0.5 rounded-full text-[10px] font-bold border ${scan.status === "settled" ? "bg-green-100 text-green-700 border-green-200" : "bg-amber-100 text-amber-700 border-amber-200"}`}>
                    {scan.refundCents}c
                  </span>
                </div>
              ))}
            </div>
          ) : (
            <p className="text-slate-400 text-[13px]">No activity yet</p>
          )}
            </>
          )}

          <PayoutDestinationSection savedPayout={savedPayout} onSaved={setSavedPayout} />

          <CashoutSection
            clearedCents={effectiveClearedCents}
            waiting={waiting}
            savedPayout={savedPayout}
            onCashedOut={(amount) => {
              setCashedOutCents((prev) => prev + amount);
              onRefresh?.();
            }}
          />

          <InviteFriends
            user={user}
            recoveredHouseholdId={savedPayout?.householdId}
            parentStats={streetStats}
            parentMeta={householdMeta}
          />

          <div className="mt-4 grid grid-cols-2 gap-2">
            <Link href="/bags"
              onClick={onClose}
              className="bg-slate-50 hover:bg-slate-100 border border-slate-200 text-slate-800 font-semibold py-2.5 px-3 rounded-xl text-[12px] transition-colors flex items-center justify-center gap-1.5">
              <Package className="w-3.5 h-3.5 text-emerald-600" />
              Home Bag Tags
            </Link>
            <Link href="/marketplace"
              onClick={onClose}
              className="bg-emerald-50 hover:bg-emerald-100 border border-emerald-200 text-emerald-800 font-semibold py-2.5 px-3 rounded-xl text-[12px] transition-colors flex items-center justify-center gap-1.5">
              <Truck className="w-3.5 h-3.5 text-emerald-600" />
              Suburb Map
            </Link>
          </div>

          <Link href="/runner/signup"
            className="mt-2 w-full text-slate-600 hover:text-slate-900 font-medium py-3 rounded-xl text-[13px] transition-colors flex items-center justify-center gap-2">
            <Car className="w-4 h-4" />
            Become a Runner
          </Link>

          <button
            type="button"
            onClick={() => {
              clearAuth();
              window.location.href = "/login";
            }}
            className="mt-3 w-full text-slate-500 hover:text-slate-900 font-medium py-3 rounded-xl text-[13px] transition-colors flex items-center justify-center gap-2"
          >
            <LogOut className="w-4 h-4" />
            Log Out
          </button>

          <button
            type="button"
            onClick={async () => {
              if (!confirm("Permanently delete your account, all scans and earnings? This cannot be undone.")) return;
              const token = localStorage.getItem("goodsort_token");
              const profileId = readStoredProfileId() || "";
              if (!profileId || !token) return;
              const res = await fetch(apiUrl(`/api/profiles/${profileId}`), {
                method: "DELETE",
                headers: { Authorization: `Bearer ${token}` },
              });
              if (res.status === 401) {
                clearAuth();
                window.location.href = "/login";
                return;
              }
              if (res.ok) {
                clearAuth();
                localStorage.clear();
                window.location.href = "/";
              } else {
                const data = await res.json().catch(() => ({} as { error?: string }));
                alert(data.error || "Failed to delete account. Please try again.");
              }
            }}
            className="w-full text-red-500 hover:text-red-600 font-medium py-3 rounded-xl text-[12px] transition-colors flex items-center justify-center gap-2"
          >
            <Trash2 className="w-4 h-4" />
            Delete Account
          </button>
        </div>
      </div>
    </div>
  );
}

function StatCard({ icon: Icon, label, value }: { icon: React.ElementType; label: string; value: string }) {
  return (
    <div className="bg-slate-50 rounded-xl p-3 text-center border border-slate-200">
      <Icon className="w-4 h-4 text-green-600/60 mx-auto mb-1.5" />
      <p className="text-base font-display font-extrabold text-slate-900">{value}</p>
      <p className="text-[9px] text-slate-400 uppercase tracking-[0.15em] mt-0.5">{label}</p>
    </div>
  );
}

function InviteFriends({
  user,
  recoveredHouseholdId,
  parentStats,
  parentMeta,
}: {
  user: User;
  recoveredHouseholdId?: string | null;
  parentStats?: { households: number; containers: number; needed: number; dayName: string | null; live?: boolean } | null;
  parentMeta?: { suburb: string | null; binDay: number | null; building: boolean } | null;
}) {
  const [suburb, setSuburb] = useState<string | null>(null);
  const [binDay, setBinDay] = useState<number | null>(null);
  const [growth, setGrowth] = useState<GrowthSuburb | null>(null);
  const [building, setBuilding] = useState(false);
  const [profileId, setProfileId] = useState<string | undefined>(undefined);
  const effectiveSuburb = parentMeta?.suburb ?? suburb;
  const effectiveBinDay = parentMeta?.binDay ?? binDay;
  const effectiveBuilding = parentMeta?.building ?? building;
  const inviteUrl = streetInviteUrl({ suburb: effectiveSuburb, day: effectiveBinDay, profileId });

  useEffect(() => {
    try {
      setProfileId(readStoredProfileId());
      const profile = JSON.parse(localStorage.getItem("goodsort_profile") || "{}");
      const hhId = (typeof profile.householdId === "string" && profile.householdId)
        ? profile.householdId
        : (recoveredHouseholdId || "");
      if (!hhId) return;
      Promise.all([
        fetch(apiUrl(`/api/households/${hhId}`), { headers: authHeaders() }).then((r) => (r.ok ? r.json() : null)),
        fetch(apiUrl("/api/growth/brisbane"), { cache: "no-store" }).then((r) => (r.ok ? r.json() : null)),
      ])
        .then(([hh, g]) => {
          if (hh?.suburb) setSuburb(hh.suburb);
          if (hh?.councilCollectionDay != null) setBinDay(hh.councilCollectionDay);
          setBuilding(hh?.type === "unit_complex");
          const match = g?.suburbs?.find((s: GrowthSuburb) => sameSuburb(s.suburb, hh?.suburb));
          if (match) setGrowth(match);
        })
        .catch(() => {});
    } catch { /* ignore */ }
  }, [recoveredHouseholdId, user.totalContainers]);

  const fallbackCluster = streetStatsForViewer(growth, effectiveBinDay, !effectiveBuilding);
  const containers = parentStats?.containers ?? fallbackCluster.containers;
  const needed = parentStats?.needed ?? fallbackCluster.needed;
  const waiting = parentStats?.households ?? fallbackCluster.households;
  const dayLive = parentStats?.live ?? fallbackCluster.live;
  const dayName = parentStats?.dayName ?? fallbackCluster?.dayName;
  const message = inviteMessage(inviteUrl, effectiveSuburb, {
    dayName,
    containers,
    households: waiting,
    needed,
    live: dayLive,
  });

  return (
    <div className="mt-5 bg-green-50 border border-green-200 rounded-xl p-4">
      <div className="flex items-center gap-2 mb-2">
        <Users className="w-4 h-4 text-green-600" />
        <p className="text-[13px] font-bold text-green-800">Invite the street</p>
      </div>
      <p className="text-[12px] text-green-700/70 mb-3">
        {effectiveBuilding
          ? (dayLive
            ? "On-demand Runner pickups are active nearby. Common-area pickups are phase 2 — invite more houses to scan."
            : `${waiting} house${waiting === 1 ? "" : "s"} scanning near ${titleSuburb(effectiveSuburb ?? "") || "your suburb"}. Invite neighbours to grow your 3 km pickup pool.`)
          : (dayLive
          ? "Local Runner runs are ready nearby. Share so more neighbours opt in when bags are full."
          : `${(containers ?? waiting).toLocaleString()} container${(containers ?? waiting) === 1 ? "" : "s"} scanned in ${titleSuburb(effectiveSuburb ?? "") || "your suburb"}. Every neighbour who opts in within 3 km gets your Runner dispatched faster.`)}
      </p>
      {(effectiveBuilding || canonicalSuburb(effectiveSuburb) !== null) && (
        <InviteActions url={inviteUrl} message={message} compact />
      )}
    </div>
  );
}

function PayoutDestinationSection({
  savedPayout,
  onSaved,
}: {
  savedPayout: SavedPayoutSummary | null;
  onSaved: (next: SavedPayoutSummary) => void;
}) {
  const [editing, setEditing] = useState(false);
  const [method, setMethod] = useState<PayoutMethodChoice>("payid");
  const [payIdType, setPayIdType] = useState<PayIdTypeChoice>("email");
  const [payIdValue, setPayIdValue] = useState("");
  const [bsb, setBsb] = useState("");
  const [accountNumber, setAccountNumber] = useState("");
  const [accountName, setAccountName] = useState("");
  const [defaultEmail, setDefaultEmail] = useState("");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [savedFlash, setSavedFlash] = useState(false);

  useEffect(() => {
    try {
      const p = JSON.parse(localStorage.getItem("goodsort_profile") || "{}");
      if (typeof p.email === "string" && p.email) {
        setDefaultEmail(p.email);
        setPayIdValue((prev) => prev || p.email);
      }
      if (typeof p.name === "string" && p.name && p.name !== "New User" && p.name !== "You") {
        setAccountName((prev) => prev || p.name);
      }
    } catch { /* ignore */ }
  }, []);

  useEffect(() => {
    if (!savedPayout) return;
    if (savedPayout.preferredPayoutMethod === "aba" || savedPayout.preferredPayoutMethod === "payid") {
      setMethod(savedPayout.preferredPayoutMethod);
    }
    if (savedPayout.payIdType === "email" || savedPayout.payIdType === "phone" || savedPayout.payIdType === "abn") {
      setPayIdType(savedPayout.payIdType);
    }
    if (savedPayout.payIdValue) setPayIdValue(savedPayout.payIdValue);
    if (savedPayout.bankBsb) setBsb(savedPayout.bankBsb);
    if (savedPayout.bankAccountNumber) setAccountNumber(savedPayout.bankAccountNumber);
    if (savedPayout.bankAccountName) setAccountName(savedPayout.bankAccountName);
  }, [savedPayout]);

  const summaryLabel = formatSavedPayoutLabel(savedPayout);

  async function savePayout() {
    const validationErr = validateClientPayout({
      method,
      payIdType,
      payIdValue,
      bsb,
      accountNumber,
      accountName,
    });
    if (validationErr) {
      setError(validationErr);
      return;
    }
    setSaving(true);
    setError("");
    try {
      const res = await fetch(apiUrl("/api/profiles/me/payout"), {
        method: "PUT",
        headers: authHeaders(),
        body: JSON.stringify({
          method,
          payIdType: method === "payid" ? payIdType : null,
          payIdValue: method === "payid" ? payIdValue.trim() : null,
          bsb: method === "aba" ? bsb : null,
          accountNumber: method === "aba" ? accountNumber : null,
          accountName: accountName.trim(),
        }),
      });
      if (res.status === 401) {
        clearAuth();
        setError("Your session expired — please sign in again.");
        setSaving(false);
        return;
      }
      if (!res.ok) {
        const data = await res.json().catch(() => ({} as { error?: string }));
        setError(data.error || "Couldn't save payout details.");
        setSaving(false);
        return;
      }
      const next = (await res.json()) as SavedPayoutSummary;
      onSaved(next);
      setEditing(false);
      setSaving(false);
      setSavedFlash(true);
      setTimeout(() => setSavedFlash(false), 2500);
    } catch {
      setError("Something went wrong");
      setSaving(false);
    }
  }

  if (!editing) {
    return (
      <div className="mt-5 rounded-xl border border-slate-200 bg-slate-50 px-3.5 py-3">
        <div className="flex items-center justify-between gap-2">
          <div className="min-w-0">
            <p className="text-[10px] font-bold uppercase tracking-wider text-slate-400">
              Payout destination
            </p>
            <p className="text-[12px] font-semibold text-slate-800 truncate mt-0.5">
              {summaryLabel ?? "Not added yet (PayID or BSB)"}
            </p>
          </div>
          <button
            type="button"
            onClick={() => {
              setError("");
              setEditing(true);
            }}
            className="text-[13px] font-bold text-green-700 hover:text-green-900 shrink-0 min-h-[40px] min-w-[44px] px-2.5 -mr-2 inline-flex items-center justify-center rounded-lg hover:bg-green-50 transition-colors"
          >
            {summaryLabel ? "Edit" : "Add"}
          </button>
        </div>
        {savedFlash && (
          <p className="text-[11px] font-semibold text-green-700 mt-1">✓ Payout details saved</p>
        )}
      </div>
    );
  }

  return (
    <div className="mt-5 rounded-xl border border-slate-200 bg-slate-50 p-3.5 space-y-2.5">
      <div className="flex items-center justify-between">
        <p className="text-[12px] font-bold text-slate-900">How we pay you</p>
        <button
          type="button"
          onClick={() => setEditing(false)}
          className="text-[11px] font-medium text-slate-400 hover:text-slate-600"
        >
          Cancel
        </button>
      </div>
      <PayoutFields
        method={method}
        onMethodChange={setMethod}
        payIdType={payIdType}
        onPayIdTypeChange={setPayIdType}
        payIdValue={payIdValue}
        onPayIdValueChange={setPayIdValue}
        bsb={bsb}
        onBsbChange={setBsb}
        accountNumber={accountNumber}
        onAccountNumberChange={setAccountNumber}
        accountName={accountName}
        onAccountNameChange={setAccountName}
        defaultEmail={defaultEmail}
      />
      {error && <p className="text-[11px] text-red-600 font-medium">{error}</p>}
      <button
        type="button"
        onClick={savePayout}
        disabled={saving}
        className="w-full bg-gradient-to-b from-green-500 to-green-600 text-white font-bold py-2.5 rounded-xl text-[12px] disabled:opacity-50 min-h-[40px]"
      >
        {saving ? "Saving..." : "Save payout details"}
      </button>
    </div>
  );
}

const MAX_SINGLE_CASHOUT_CENTS = 99_999_999;

function CashoutSection({
  clearedCents,
  waiting,
  savedPayout,
  onCashedOut,
}: {
  clearedCents: number;
  waiting?: boolean;
  savedPayout?: SavedPayoutSummary | null;
  onCashedOut?: (amountCents: number) => void;
}) {
  const fieldId = useId();
  const [showForm, setShowForm] = useState(false);
  const [payoutMethod, setPayoutMethod] = useState<"payid" | "aba">("payid");
  const [payIdType, setPayIdType] = useState<"email" | "phone" | "abn">("email");
  const [payIdValue, setPayIdValue] = useState("");
  const [bsb, setBsb] = useState("");
  const [accountNumber, setAccountNumber] = useState("");
  const [accountName, setAccountName] = useState("");
  const [loading, setLoading] = useState(false);
  const [success, setSuccess] = useState(false);
  const [error, setError] = useState("");
  const [abaOpen, setAbaOpen] = useState<boolean | null>(null);
  const [payIdOpen, setPayIdOpen] = useState<boolean | null>(null);
  // Declared with the others, above every early return (see hook-order.test.ts).
  const [showHint, setShowHint] = useState(false);

  useEffect(() => {
    fetch(apiUrl("/api/cashout/status"))
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => {
        if (d) {
          const isAba = Boolean(d.open);
          const isPayId = typeof d.payIdOpen === "boolean" ? d.payIdOpen : isAba;
          setAbaOpen(isAba);
          setPayIdOpen(isPayId);
          if (!isPayId && isAba) setPayoutMethod("aba");
        }
      })
      .catch(() => {
        setAbaOpen(false);
        setPayIdOpen(false);
      });
  }, []);

  useEffect(() => {
    if (!savedPayout?.hasPayoutDetails) return;
    if (savedPayout.preferredPayoutMethod === "aba" || savedPayout.preferredPayoutMethod === "payid") {
      setPayoutMethod(savedPayout.preferredPayoutMethod);
    }
    if (savedPayout.payIdType === "email" || savedPayout.payIdType === "phone" || savedPayout.payIdType === "abn") {
      setPayIdType(savedPayout.payIdType);
    }
    if (savedPayout.payIdValue) setPayIdValue(savedPayout.payIdValue);
    if (savedPayout.bankBsb) setBsb(savedPayout.bankBsb);
    if (savedPayout.bankAccountNumber) setAccountNumber(savedPayout.bankAccountNumber);
    if (savedPayout.bankAccountName) setAccountName(savedPayout.bankAccountName);
  }, [savedPayout]);

  const minCashout = 2000; // $20 in cents
  const requestAmountCents = Math.min(clearedCents, MAX_SINGLE_CASHOUT_CENTS);
  const anyPayoutOpen = abaOpen === true || payIdOpen === true;
  const canCashout = anyPayoutOpen && requestAmountCents >= minCashout;

  async function handleCashout() {
    if (!canCashout || !accountName) return;
    const validationErr = validateClientPayout({
      method: payoutMethod,
      payIdType,
      payIdValue,
      bsb,
      accountNumber,
      accountName,
    });
    if (validationErr) {
      setError(validationErr);
      return;
    }

    if (payoutMethod === "payid") {
      setLoading(true);
      setError("");
      try {
        const res = await fetch(apiUrl("/api/cashout/payid"), {
          method: "POST",
          headers: authHeaders(),
          body: JSON.stringify({
            amountCents: requestAmountCents,
            payIdType,
            payIdValue: payIdValue.trim(),
            accountName: accountName.trim(),
          }),
        });
        if (res.status === 401) {
          clearAuth();
          setError("Your session expired — please sign in again.");
          setLoading(false);
          return;
        }
        if (!res.ok) {
          const data = await res.json().catch(() => ({}));
          setError(data.error || "PayID cashout failed");
          setLoading(false);
          return;
        }
        setSuccess(true);
        setLoading(false);
        onCashedOut?.(requestAmountCents);
      } catch {
        setError("Something went wrong");
        setLoading(false);
      }
      return;
    }

    const cleanBsb = bsb.replace(/\D/g, "");
    const cleanAccount = accountNumber.replace(/\D/g, "");
    setLoading(true);
    setError("");

    try {
      const userId = readStoredProfileId() || "";
      const res = await fetch(apiUrl("/api/cashout"), {
        method: "POST",
        headers: authHeaders(),
        body: JSON.stringify({
          userId,
          amountCents: requestAmountCents,
          bsb: cleanBsb,
          accountNumber: cleanAccount,
          accountName: accountName.trim(),
        }),
      });

      if (res.status === 401) {
        clearAuth();
        setError("Your session expired — please sign in again.");
        setLoading(false);
        return;
      }
      if (!res.ok) {
        const data = await res.json().catch(() => ({}));
        setError(data.error || "Cashout failed");
        setLoading(false);
        return;
      }

      setSuccess(true);
      setLoading(false);
      onCashedOut?.(requestAmountCents);
    } catch {
      setError("Something went wrong");
      setLoading(false);
    }
  }

  if (success) {
    return (
      <div className="mt-6 bg-green-50 border border-green-200 rounded-xl p-4 text-center">
        <CheckCircle className="w-6 h-6 text-green-600 mx-auto mb-2" />
        <p className="text-[13px] font-semibold text-green-700">Cashout requested</p>
        <p className="text-[11px] text-green-600 mt-1">
          {payoutMethod === "payid"
            ? "Queued for the next PayID transfer."
            : "Queued for the next weekly bank transfer."}
        </p>
      </div>
    );
  }

  const remaining = Math.max(0, minCashout - clearedCents);
  const moreContainers = Math.ceil(remaining / 8);
  if (!showForm) {
    return (
      <div className="mt-3">
        <button
          type="button"
          onClick={() => canCashout ? setShowForm(true) : setShowHint(v => !v)}
          className={`w-full py-3 rounded-xl text-[13px] font-semibold flex items-center justify-center gap-2 transition-all ${
            canCashout
              ? "bg-gradient-to-b from-green-500 to-green-600 text-white shadow-lg shadow-green-600/20"
              : "bg-white border border-slate-200 text-slate-700 hover:border-green-300"
          }`}
        >
          <Wallet className="w-4 h-4" />
          {canCashout
            ? `Cash Out $${(requestAmountCents / 100).toFixed(2)} (PayID / BSB)`
            : `Cash Out  ·  $${(clearedCents / 100).toFixed(2)} available`}
        </button>
        {!canCashout && showHint && (
          <div className="mt-2 bg-amber-50 border border-amber-200 rounded-xl p-3 text-[12px] text-amber-900 leading-relaxed">
            {abaOpen === false && payIdOpen === false
              ? <>PayID &amp; bank transfers are not live yet. Credits stay safely on your account until payouts open.</>
              : waiting
              ? <>Credits clear after a Runner collects your QR bags and settles the run. Cash out from $20 via PayID or BSB.</>
              : <>You need <b>$20</b> to cash out. You have <b>${(clearedCents / 100).toFixed(2)}</b>, just <b>${(remaining / 100).toFixed(2)}</b> to go (≈ {moreContainers} more container{moreContainers === 1 ? "" : "s"}).</>}
          </div>
        )}
      </div>
    );
  }

  const submitDisabled =
    loading ||
    !accountName.trim() ||
    (payoutMethod === "payid" ? !payIdValue.trim() : !bsb || !accountNumber);

  return (
    <div className="mt-6 bg-slate-50 border border-slate-200 rounded-xl p-4">
      <div className="flex justify-between items-center mb-3">
        <p className="text-[13px] font-semibold text-slate-900">Cash Out ${(requestAmountCents / 100).toFixed(2)}</p>
        <button type="button" onClick={() => setShowForm(false)} className="text-slate-400 text-[11px]">Cancel</button>
      </div>

      <div className="grid grid-cols-2 gap-1.5 p-1 bg-slate-200/70 rounded-lg mb-3">
        <button
          type="button"
          disabled={!payIdOpen}
          onClick={() => setPayoutMethod("payid")}
          className={`py-1.5 rounded-md text-xs font-bold transition-all ${
            payoutMethod === "payid"
              ? "bg-white text-slate-900 shadow-sm"
              : "text-slate-500 disabled:opacity-40"
          }`}
        >
          PayID
        </button>
        <button
          type="button"
          disabled={!abaOpen}
          onClick={() => setPayoutMethod("aba")}
          className={`py-1.5 rounded-md text-xs font-bold transition-all ${
            payoutMethod === "aba"
              ? "bg-white text-slate-900 shadow-sm"
              : "text-slate-500 disabled:opacity-40"
          }`}
        >
          BSB + Account
        </button>
      </div>

      <div className="space-y-2.5">
        {payoutMethod === "payid" ? (
          <>
            <div>
              <label htmlFor={`${fieldId}-payid-type`} className="block text-[11px] font-semibold text-slate-500 mb-1">PayID Type</label>
              <select
                id={`${fieldId}-payid-type`}
                aria-label="PayID Type"
                value={payIdType}
                onChange={(e) => setPayIdType(e.target.value as "email" | "phone" | "abn")}
                className="w-full border border-slate-200 bg-white rounded-lg px-3 py-2.5 text-base text-slate-900"
              >
                <option value="email">Email Address</option>
                <option value="phone">Mobile Number</option>
                <option value="abn">ABN (11 digits)</option>
              </select>
            </div>
            <div>
              <label htmlFor={`${fieldId}-payid-value`} className="block text-[11px] font-semibold text-slate-500 mb-1">PayID</label>
              <input
                id={`${fieldId}-payid-value`}
                type="text"
                value={payIdValue}
                onChange={(e) => setPayIdValue(e.target.value)}
                placeholder={
                  payIdType === "email"
                    ? "you@example.com"
                    : payIdType === "phone"
                    ? "0412 345 678"
                    : "12 345 678 901"
                }
                className="w-full border border-slate-200 bg-white rounded-lg px-3 py-2.5 text-base text-slate-900 placeholder-slate-300 focus:outline-none focus:ring-2 focus:ring-green-500/30 focus:border-green-500"
              />
            </div>
          </>
        ) : (
          <>
            <div>
              <label htmlFor={`${fieldId}-bsb`} className="block text-[11px] font-semibold text-slate-500 mb-1">BSB</label>
              <input
                id={`${fieldId}-bsb`}
                type="text"
                inputMode="numeric"
                maxLength={7}
                value={bsb}
                onChange={(e) => setBsb(e.target.value)}
                placeholder="000-000"
                className="w-full border border-slate-200 bg-white rounded-lg px-3 py-2.5 text-base text-slate-900 placeholder-slate-300 focus:outline-none focus:ring-2 focus:ring-green-500/30 focus:border-green-500"
              />
            </div>
            <div>
              <label htmlFor={`${fieldId}-account`} className="block text-[11px] font-semibold text-slate-500 mb-1">Account Number</label>
              <input
                id={`${fieldId}-account`}
                type="text"
                inputMode="numeric"
                maxLength={9}
                value={accountNumber}
                onChange={(e) => setAccountNumber(e.target.value)}
                placeholder="Account number"
                className="w-full border border-slate-200 bg-white rounded-lg px-3 py-2.5 text-base text-slate-900 placeholder-slate-300 focus:outline-none focus:ring-2 focus:ring-green-500/30 focus:border-green-500"
              />
            </div>
          </>
        )}
        <div>
          <label htmlFor={`${fieldId}-name`} className="block text-[11px] font-semibold text-slate-500 mb-1">Payee Account Name</label>
          <input
            id={`${fieldId}-name`}
            type="text"
            value={accountName}
            onChange={(e) => setAccountName(e.target.value)}
            placeholder="John Smith"
            className="w-full border border-slate-200 bg-white rounded-lg px-3 py-2.5 text-base text-slate-900 placeholder-slate-300 focus:outline-none focus:ring-2 focus:ring-green-500/30 focus:border-green-500"
          />
        </div>
      </div>

      {error && <p className="text-red-500 text-[11px] mt-2">{error}</p>}

      <button
        type="button"
        onClick={handleCashout}
        disabled={submitDisabled}
        className="mt-3 w-full bg-gradient-to-b from-green-500 to-green-600 text-white font-extrabold py-3 rounded-xl text-[13px] shadow-lg shadow-green-600/20 disabled:opacity-50 min-h-[44px]"
      >
        {loading ? "Processing..." : `Transfer $${(requestAmountCents / 100).toFixed(2)}`}
      </button>

      <p className="text-[10px] text-slate-400 mt-2 text-center">
        {payoutMethod === "payid" ? "Paid to your PayID" : "Paid by weekly bank transfer"}
      </p>
    </div>
  );
}
