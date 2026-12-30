"use client";

import { useState } from "react";
import { CheckCircle, Download, Sparkles } from "lucide-react";
import { renderStoryCardPng } from "@/lib/story-card";
import { track } from "@/lib/analytics";

export function StoryCardButton({
  url,
  suburb,
  containers,
  creditCents,
  compact,
}: {
  url: string;
  suburb?: string | null;
  containers?: number;
  creditCents?: number;
  compact?: boolean;
}) {
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState<string | null>(null);

  async function handleGenerate() {
    if (busy) return;
    setBusy(true);
    setStatus(null);
    try {
      const blob = await renderStoryCardPng({ url, suburb, containers, creditCents });
      track("story_card_generated", { suburb: suburb ?? null });

      const file = new File([blob], "thegoodsort-story.png", { type: "image/png" });
      if (
        typeof navigator !== "undefined" &&
        typeof navigator.canShare === "function" &&
        navigator.canShare({ files: [file] })
      ) {
        try {
          await navigator.share({
            files: [file],
            title: "The Good Sort",
            text: "Scan cans at home for 10¢ in Brisbane — thegoodsort.org",
          });
          setStatus("Story card shared");
          setTimeout(() => setStatus(null), 2600);
          setBusy(false);
          return;
        } catch {
          // User cancelled share sheet or platform rejected — fall through to download
        }
      }

      const objectUrl = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = objectUrl;
      a.download = "thegoodsort-story.png";
      document.body.appendChild(a);
      a.click();
      document.body.removeChild(a);
      setTimeout(() => URL.revokeObjectURL(objectUrl), 1500);
      setStatus("Story card saved — add to IG Stories");
      setTimeout(() => setStatus(null), 3200);
    } catch {
      setStatus("Could not build Story card");
      setTimeout(() => setStatus(null), 2600);
    } finally {
      setBusy(false);
    }
  }

  const cls = compact
    ? "w-full font-bold py-2.5 rounded-xl text-[12px] min-h-[44px] flex items-center justify-center gap-1.5"
    : "w-full font-extrabold py-4 rounded-2xl text-[15px] min-h-[52px] flex items-center justify-center gap-2";

  return (
    <button
      type="button"
      disabled={busy}
      onClick={handleGenerate}
      className={`${cls} bg-gradient-to-r from-[#833ab4] via-[#fd1d1d] to-[#fcb045] hover:opacity-95 disabled:opacity-60 text-white shadow-md shadow-slate-950/25 transition-opacity`}
    >
      {status ? (
        <>
          <CheckCircle className={compact ? "w-4 h-4" : "w-5 h-5"} />
          {status}
        </>
      ) : busy ? (
        <>
          <Download className={compact ? "w-4 h-4" : "w-5 h-5"} />
          Building Story card...
        </>
      ) : (
        <>
          <Sparkles className={compact ? "w-4 h-4" : "w-5 h-5"} />
          {compact ? "IG Story card (9:16)" : "Share IG Story card (9:16)"}
        </>
      )}
    </button>
  );
}
