"use client";

import { useState, useRef, useCallback, useEffect } from "react";
import { ScanBarcode, MapPin, X, QrCode, ChevronUp } from "lucide-react";
import { type SortBin, type User, formatCents } from "@/lib/store";
import { apiUrl, authHeaders, hasValidToken } from "@/lib/config";
import { PoweredByTailor } from "@/app/components/shared/powered-by-tailor";
import { WaitlistCard } from "@/app/components/shared/waitlist-card";
import { CollectionNightCard } from "@/app/components/shared/collection-night-card";
import { isCollecting, LIVE_VOLUME_THRESHOLD } from "@/lib/brisbane";
import Link from "next/link";

export type HouseholdStatus = {
  id: string;
  binIsOut: boolean;
  adminStaged?: boolean;
  suburb?: string | null;
  councilCollectionDay?: number | null;
  binStatus?: string | null;
  type?: string | null;
  areaLive?: boolean;
  needed?: number;
  households?: number;
  containers?: number;
  dayName?: string | null;
};

interface SorterSheetProps {
  user: User;
  bins: SortBin[];
  selectedBin: SortBin | null;
  household: HouseholdStatus | null;
  nextPickup: string | null;
  onBinOut: () => void;
  onScanPress: () => void;
  onDataUpdate: () => void;
  onDeselectBin: () => void;
}

export function SorterSheet({
  user, bins, selectedBin, household, nextPickup,
  onBinOut, onScanPress, onDataUpdate, onDeselectBin,
}: SorterSheetProps) {
  const activeBins = bins.filter((b) => b.status === "active" || b.status === "full");
  const [expanded, setExpanded] = useState(false);
  const [hasPayoutDetails, setHasPayoutDetails] = useState<boolean | null>(null);

  useEffect(() => {
    if (!hasValidToken()) return;
    fetch(apiUrl("/api/profiles/me/payout"), { headers: authHeaders() })
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => {
        if (d && typeof d.hasPayoutDetails === "boolean") {
          setHasPayoutDetails(d.hasPayoutDetails);
        }
      })
      .catch(() => {});
  }, []);

  // Drag state
  const dragRef = useRef({ startY: 0, dragging: false });

  const onTouchStart = useCallback((e: React.TouchEvent) => {
    dragRef.current = { startY: e.touches[0].clientY, dragging: true };
  }, []);

  const onTouchEnd = useCallback((e: React.TouchEvent) => {
    if (!dragRef.current.dragging) return;
    const delta = e.changedTouches[0].clientY - dragRef.current.startY;
    dragRef.current.dragging = false;
    // Swipe down > 40px = collapse, swipe up > 40px = expand
    if (delta > 40) setExpanded(false);
    else if (delta < -40) setExpanded(true);
  }, []);

  // Force expand when a bin is selected
  const isExpanded = expanded || !!selectedBin;

  return (
    <div className="fixed inset-x-0 bottom-0 z-40 pointer-events-none">
      <div className="pointer-events-auto glass-strong rounded-t-[2rem] shadow-[0_-4px_40px_rgba(0,0,0,0.06)] border-t border-white/40 transition-all duration-400"
        style={{ maxHeight: isExpanded ? "75dvh" : undefined }}>

        {/* Drag handle */}
        <div
          className="flex flex-col items-center pt-3 pb-1.5 cursor-grab active:cursor-grabbing"
          onTouchStart={onTouchStart}
          onTouchEnd={onTouchEnd}
          onClick={() => setExpanded(!expanded)}
          style={{ touchAction: "none" }}
        >
          <div className="w-9 h-[4px] bg-slate-300/60 rounded-full" />
          {!isExpanded && !selectedBin && (
            <ChevronUp className="w-4 h-4 text-slate-300 mt-1 animate-pulse" />
          )}
        </div>

        <div className="px-5 pt-2 overflow-y-auto" style={{
          paddingBottom: "max(2rem, env(safe-area-inset-bottom))",
          maxHeight: isExpanded ? "calc(75dvh - 3rem)" : undefined,
        }}>

          {/* ═══════ IDLE ═══════ */}
          {!selectedBin && (
            <>
              {/* Balance */}
              <div className="mb-4">
                <p className="text-[12px] text-slate-400 font-semibold uppercase tracking-[0.12em] mb-1">Balance</p>
                <div className="flex items-baseline gap-2">
                  <p className="text-[2.75rem] font-display font-extrabold text-slate-900 leading-none tracking-tight">
                    {formatCents(user.clearedCents)}
                  </p>
                  {user.pendingCents > 0 && (
                    <span className="text-green-600/50 text-[13px] font-semibold">+{formatCents(user.pendingCents)}</span>
                  )}
                </div>
              </div>

              {household && !isCollecting(household.binStatus) && (
                <WaitlistCard
                  suburb={household.suburb}
                  households={household.households ?? (household.type === "unit_complex" ? 0 : 1)}
                  containers={household.containers ?? 0}
                  building={household.type === "unit_complex"}
                  needed={household.needed ?? LIVE_VOLUME_THRESHOLD}
                  live={!!household.areaLive}
                  binStatus={household.binStatus}
                  dayName={household.dayName}
                  day={household.councilCollectionDay}
                />
              )}

              <CollectionNightCard
                nextPickup={nextPickup}
                confirmed={isCollecting(household?.binStatus)}
                unlocked={!!household?.areaLive || household?.binStatus === "allocated"}
                dayName={household?.dayName}
              />

              {household && isCollecting(household.binStatus) && (
                <button type="button" onClick={onBinOut}
                  className={`w-full font-extrabold py-4 rounded-2xl text-[15px] mb-3 min-h-[48px] border-2 ${
                    household.binIsOut || household.adminStaged
                      ? "bg-green-50 border-green-500 text-green-800"
                      : "bg-gradient-to-b from-green-500 to-green-600 text-white border-transparent"
                  }`}>
                  {household.binIsOut || household.adminStaged ? "Pickup requested ✓ — tap to cancel" : "Request pickup when ready"}
                </button>
              )}

              <button type="button" onClick={onScanPress}
                className="w-full bg-white border border-slate-200 text-slate-700 font-semibold py-3 rounded-2xl text-[13px] mb-2.5 flex items-center justify-center gap-2 min-h-[44px]">
                <ScanBarcode className="w-4 h-4" />
                Scan a container · 10¢
              </button>

              <div className="grid grid-cols-2 gap-2 mb-4">
                <Link
                  href="/bags"
                  className="bg-violet-50 border border-violet-200 text-violet-900 font-bold py-2.5 px-3 rounded-xl text-[12px] flex items-center justify-center gap-1.5 min-h-[42px] hover:bg-violet-100"
                >
                  <QrCode className="w-3.5 h-3.5 text-violet-700" />
                  Tag home bags
                </Link>
                <Link
                  href="/marketplace"
                  className="bg-emerald-50 border border-emerald-200 text-emerald-900 font-bold py-2.5 px-3 rounded-xl text-[12px] flex items-center justify-center gap-1.5 min-h-[42px] hover:bg-emerald-100"
                >
                  <MapPin className="w-3.5 h-3.5 text-emerald-700" />
                  Suburb map
                </Link>
              </div>

              {hasPayoutDetails === false && (
                <Link
                  href="/onboard"
                  className="block mb-4 text-center text-[13px] font-semibold text-emerald-900 bg-emerald-50 border border-emerald-200 rounded-xl py-3 px-3"
                >
                  Add your PayID or bank details so we can pay you →
                </Link>
              )}

              {/* Expandable content below the fold */}
              {isExpanded && (
                <>
                  {/* Nearby bins */}
                  <div className="mb-4">
                    <div className="flex items-center gap-2 mb-3">
                      <MapPin className="w-3.5 h-3.5 text-slate-400" />
                      <p className="text-[12px] text-slate-400 font-semibold uppercase tracking-[0.12em]">
                        Nearby bins ({activeBins.length})
                      </p>
                    </div>

                    {activeBins.length > 0 ? (
                      <div className="space-y-1.5">
                        {activeBins.slice(0, 4).map((bin) => (
                          <div key={bin.id} className="flex items-center gap-3 py-2.5 px-3 glass rounded-xl border border-white/40">
                            <div className={`w-8 h-8 rounded-lg flex items-center justify-center text-white text-sm ${
                              bin.pendingContainers >= 200 ? "bg-red-500" : bin.pendingContainers >= 50 ? "bg-amber-500" : "bg-green-500"
                            }`}>
                              ♻
                            </div>
                            <div className="flex-1 min-w-0">
                              <p className="text-[13px] text-slate-700 font-medium truncate">{bin.name}</p>
                              <p className="text-[11px] text-slate-400">{bin.code} · {bin.pendingContainers} containers</p>
                            </div>
                            <Link href={`/scan?bin=${bin.code}`}
                              aria-label={`Scan at ${bin.name}`}
                              className="p-2 rounded-lg bg-green-50 text-green-600 min-w-[36px] min-h-[36px] flex items-center justify-center">
                              <QrCode className="w-4 h-4" />
                            </Link>
                          </div>
                        ))}
                      </div>
                    ) : (
                      <div className="glass rounded-2xl p-4 border border-white/40 text-center">
                        <p className="text-slate-400 text-[13px]">No bins nearby yet</p>
                      </div>
                    )}
                  </div>

                  {/* Switch to Runner */}
                  <Link href="/runner"
                    className="block text-center text-[13px] text-slate-400 hover:text-green-600 font-medium py-2 transition-colors duration-200">
                    Switch to Runner mode →
                  </Link>

                  {/* Recent scans */}
                  {user.scans.length > 0 && (
                    <div className="mt-4">
                      <p className="text-[12px] text-slate-400 font-semibold uppercase tracking-[0.12em] mb-3">Recent</p>
                      {user.scans.slice(0, 3).map((scan) => (
                        <div key={scan.id} className="flex justify-between items-center py-3 border-b border-slate-100/60 last:border-0">
                          <div>
                            <p className="text-[13px] text-slate-700 font-medium">{scan.containerName}</p>
                            <p className="text-[12px] text-slate-400 mt-0.5">{new Date(scan.timestamp).toLocaleString("en-AU", { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" })}</p>
                          </div>
                          <span className={`inline-flex px-2.5 py-1 rounded-full text-[11px] font-bold border ${scan.status === "settled" ? "bg-green-50 text-green-700 border-green-200" : "bg-amber-50 text-amber-700 border-amber-200"}`}>
                            {scan.refundCents}c
                          </span>
                        </div>
                      ))}
                    </div>
                  )}
                </>
              )}
            </>
          )}

          {/* ═══════ BIN SELECTED ═══════ */}
          {selectedBin && (
            <>
              <div className="flex justify-between items-start mb-5">
                <div>
                  <p className="text-[11px] text-green-600 font-bold">{selectedBin.code}</p>
                  <p className="text-[17px] font-display font-extrabold text-slate-900">{selectedBin.name}</p>
                  <p className="text-[13px] text-slate-400 mt-0.5">{selectedBin.address}</p>
                  {selectedBin.hostedBy && <p className="text-[11px] text-slate-500 mt-0.5">Hosted by {selectedBin.hostedBy}</p>}
                </div>
                <button type="button" onClick={onDeselectBin} aria-label="Close bin details" className="p-2.5 -mr-1 text-slate-400 hover:text-slate-600 transition-colors duration-200 min-w-[44px] min-h-[44px] flex items-center justify-center">
                  <X className="w-5 h-5" />
                </button>
              </div>

              {/* Bin stats */}
              <div className="grid grid-cols-3 gap-2 mb-4">
                <MiniStat label="Containers" value={selectedBin.pendingContainers.toString()} />
                <MiniStat label="Weight" value={`${selectedBin.estimatedWeightKg}kg`} />
                <MiniStat label="Status" value={selectedBin.status} />
              </div>

              {/* Material breakdown */}
              {selectedBin.pendingContainers > 0 && selectedBin.materials && (
                <div className="grid grid-cols-4 gap-2 mb-4">
                  {([{key:"aluminium",label:"ALU",color:"bg-blue-500"},{key:"pet",label:"PET",color:"bg-sky-400"},{key:"glass",label:"GLASS",color:"bg-emerald-400"},{key:"other",label:"OTHER",color:"bg-orange-400"}]).map(({key, label, color}) => {
                    const mats = selectedBin.materials;
                    const count = mats ? (mats as unknown as Record<string,number>)[key] || 0 : 0;
                    return (
                      <div key={key} className="glass rounded-xl p-2.5 text-center border border-white/30">
                        <div className={`w-6 h-6 ${color} rounded-lg mx-auto mb-1.5 shadow-sm`} />
                        <p className="text-[15px] font-display font-extrabold text-slate-900">{count}</p>
                        <p className="text-[10px] text-slate-400 uppercase tracking-wider">{label}</p>
                      </div>
                    );
                  })}
                </div>
              )}

              {/* Scan at this bin */}
              <Link href={`/scan?bin=${selectedBin.code}`}
                className="block w-full bg-white border border-slate-200 text-slate-700 font-semibold py-3.5 rounded-2xl text-center text-[13px] min-h-[48px]">
                Optional: count at this bin
              </Link>
            </>
          )}
        </div>

        {isExpanded && (
          <div className="px-5 pb-4 pt-1" style={{ paddingBottom: "max(1rem, env(safe-area-inset-bottom))" }}>
            <PoweredByTailor />
          </div>
        )}
      </div>
    </div>
  );
}

function MiniStat({ label, value }: { label: string; value: string }) {
  return (
    <div className="glass rounded-xl p-3 text-center border border-white/40 shadow-sm">
      <p className="text-[15px] font-display font-extrabold text-slate-900">{value}</p>
      <p className="text-[10px] text-slate-400 uppercase tracking-[0.12em] mt-0.5">{label}</p>
    </div>
  );
}

