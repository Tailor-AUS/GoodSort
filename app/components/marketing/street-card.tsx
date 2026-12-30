"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import QRCode from "qrcode";
import { Logo } from "@/app/components/shared/logo";
import { readStoredProfileId } from "@/lib/config";
import { streetInviteUrl } from "@/lib/brisbane";

/**
 * Printable letterbox card. A street-level product gets its first neighbours
 * from letterboxes, not ads — so this has to work with no phone in hand and a
 * QR that actually scans.
 *
 * The QR is generated in the browser because it carries the sharer's `?r=`
 * referral id, which only exists client-side. With no id it still produces a
 * valid suburb link, just unattributed.
 */
export function StreetCard({ suburb, slug }: { suburb: string; slug: string }) {
  const [qr, setQr] = useState<string | null>(null);
  const [url, setUrl] = useState("");

  useEffect(() => {
    const urlParamR =
      typeof window !== "undefined"
        ? new URLSearchParams(window.location.search).get("r")?.trim() || undefined
        : undefined;
    const baseTarget = streetInviteUrl({ suburb: slug, profileId: urlParamR || readStoredProfileId() });
    const target = (() => {
      try {
        const u = new URL(baseTarget);
        u.searchParams.set("src", `card-${slug}`);
        return u.toString();
      } catch {
        return baseTarget;
      }
    })();
    setUrl(target);
    QRCode.toDataURL(target, {
      // Print-grade settings. Q tolerates ~25% damage, which a letterbox card
      // will pick up from folding, rain and cheap toner. margin 4 is the quiet
      // zone the QR spec requires — anything less and real scanners struggle.
      errorCorrectionLevel: "Q",
      margin: 4,
      width: 512,
      color: { dark: "#0f172a", light: "#ffffff" },
    })
      .then(setQr)
      .catch(() => setQr(null));
  }, [slug]);

  return (
    <>
      <style>{`
        @media print {
          @page { size: A4; margin: 10mm; }
          .no-print { display: none !important; }
          .card { break-inside: avoid; border: 1px dashed #cbd5e1 !important; }
        }
      `}</style>

      <div className="no-print mx-auto max-w-lg px-6 pt-8 pb-4 text-center">
        <div className="flex items-center justify-center gap-4 mb-3 text-[13px] font-semibold">
          <Link href={`/brisbane/${slug}`} className="text-slate-600 hover:text-slate-900 underline">
            ← Back to {suburb}
          </Link>
          <span className="text-slate-300">·</span>
          <Link href={`/flyer?suburb=${slug}`} className="text-emerald-700 hover:text-emerald-900 underline">
            Full A4 flyer
          </Link>
        </div>
        <p className="text-[13px] text-slate-500">
          Six cards per A4. Print, cut, and share them across {suburb}.
        </p>
        <button
          type="button"
          onClick={() => window.print()}
          className="mt-3 rounded-xl bg-gradient-to-b from-green-500 to-green-600 px-5 py-3 text-white font-bold text-[15px]"
        >
          Print 6-up A4 Sheet
        </button>
        {url && <p className="mt-3 break-all text-[11px] text-slate-400">{url}</p>}
      </div>

      <div className="mx-auto grid max-w-[210mm] grid-cols-1 gap-3.5 p-4 sm:grid-cols-2">
        {[0, 1, 2, 3, 4, 5].map((i) => (
          <div
            key={i}
            className="card flex items-center gap-4 rounded-2xl border border-slate-200 bg-white p-4"
          >
            <div className="flex-1 min-w-0">
              <div className="mb-2.5 flex items-center justify-between gap-2 flex-wrap">
                <div className="shrink-0 whitespace-nowrap">
                  <Logo size="sm" />
                </div>
                <span className="rounded-full bg-emerald-100 px-2.5 py-0.5 text-[10px] font-bold text-emerald-900 whitespace-nowrap shrink-0">
                  10¢ / Can
                </span>
              </div>
              <p className="font-display text-[18px] font-extrabold leading-tight text-slate-950">
                Scan, sort,<br />skip the depot.
              </p>
              <p className="mt-1.5 text-[12px] leading-snug text-slate-600">
                Scan cans, bottles &amp; QLD wine/spirit glass for 10¢. We collect from your kerb — no depot trip.
              </p>
              <p className="mt-1.5 text-[11px] font-semibold text-violet-800">
                Starting in {suburb} · thegoodsort.org
              </p>
              <p className="mt-1 text-[9px] leading-snug text-slate-400">
                10¢ sorting credit paid after pickup and depot verification.
              </p>
            </div>
            {qr ? (
              // eslint-disable-next-line @next/next/no-img-element
              <img src={qr} alt={`Scan to join in ${suburb}`} className="h-[108px] w-[108px] shrink-0" />
            ) : (
              <div className="h-[108px] w-[108px] shrink-0 rounded bg-slate-100" />
            )}
          </div>
        ))}
      </div>
    </>
  );
}
