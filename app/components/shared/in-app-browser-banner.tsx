"use client";

import { useEffect, useState } from "react";
import { Check, Copy, ExternalLink, X } from "lucide-react";
import { buildAndroidChromeIntentUrl, detectInAppBrowser, type InAppBrowserInfo } from "@/lib/in-app-browser";
import { track } from "@/lib/analytics";

const DISMISS_KEY = "goodsort_iab_dismissed";
const LOGGED_KEY = "goodsort_iab_logged";

export function InAppBrowserBanner({
  mode = "hub",
  className = "",
}: {
  mode?: "scan" | "login" | "hub";
  className?: string;
}) {
  const [info, setInfo] = useState<InAppBrowserInfo | null>(null);
  const [dismissed, setDismissed] = useState(false);
  const [intentUrl, setIntentUrl] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);

  const dismissKey = `${DISMISS_KEY}_${mode}`;

  useEffect(() => {
    if (typeof window === "undefined") return;
    const detected = detectInAppBrowser(window.navigator.userAgent || "");
    if (!detected.isInApp || !detected.appName) return;

    try {
      if (sessionStorage.getItem(dismissKey) === "1") {
        setDismissed(true);
        return;
      }
      if (sessionStorage.getItem(LOGGED_KEY) !== "1") {
        sessionStorage.setItem(LOGGED_KEY, "1");
        track("in_app_browser_detected", { path: `/iab/${detected.appName.toLowerCase()}` });
      }
    } catch {
      track("in_app_browser_detected", { path: `/iab/${detected.appName.toLowerCase()}` });
    }

    setInfo(detected);
    if (detected.isAndroid) {
      setIntentUrl(buildAndroidChromeIntentUrl(window.location.href));
    }
  }, [dismissKey]);

  if (!info?.isInApp || !info.appName || dismissed) return null;

  const message =
    mode === "scan"
      ? `Inside ${info.appName}'s browser, live camera scanning can break — open in ${info.isAndroid ? "Chrome" : "Safari"} or tap Upload Photo below.`
      : `Open in ${info.isAndroid ? "Chrome" : "Safari"} so your login and scans stay saved.`;

  async function handleCopy() {
    const url = typeof window !== "undefined" ? window.location.href : "https://thegoodsort.org/go";
    try {
      await navigator.clipboard.writeText(url);
      setCopied(true);
      setTimeout(() => setCopied(false), 2000);
    } catch {
      try {
        const el = document.createElement("textarea");
        el.value = url;
        el.setAttribute("readonly", "");
        el.style.position = "fixed";
        el.style.left = "-9999px";
        document.body.appendChild(el);
        el.select();
        document.execCommand("copy");
        document.body.removeChild(el);
        setCopied(true);
        setTimeout(() => setCopied(false), 2000);
      } catch {
        /* ignore */
      }
    }
  }

  function handleDismiss() {
    setDismissed(true);
    try {
      sessionStorage.setItem(dismissKey, "1");
    } catch {
      /* ignore */
    }
  }

  return (
    <div
      role="status"
      className={`rounded-2xl liquid-glass-amber px-3.5 py-3 text-left text-white shadow-lg ${className}`}
    >
      <div className="flex items-start justify-between gap-2">
        <div className="min-w-0 flex-1">
          <p className="text-[12px] font-bold text-white leading-snug glass-text-shadow">
            {info.appName} browser detected
          </p>
          <p className="text-[11px] text-white/95 leading-snug mt-0.5 glass-text-shadow">
            {message}
          </p>
          <div className="flex flex-wrap items-center gap-2 mt-2.5">
            {info.isAndroid && intentUrl ? (
              <a
                href={intentUrl}
                className="inline-flex items-center gap-1 min-h-[34px] rounded-full bg-white text-slate-950 px-3 py-1 text-[11px] font-extrabold shadow-sm"
              >
                <ExternalLink className="w-3.5 h-3.5" />
                Open in Chrome
              </a>
            ) : (
              <span className="inline-flex items-center min-h-[30px] rounded-full bg-white/20 border border-white/35 px-2.5 py-1 text-[11px] font-semibold text-white">
                Tap &bull;&bull;&bull; (top right) &rarr; Open in Safari
              </span>
            )}
            <button
              type="button"
              onClick={handleCopy}
              className="inline-flex items-center gap-1 min-h-[34px] rounded-full bg-white/95 hover:bg-white text-slate-950 px-3 py-1 text-[11px] font-bold shadow-sm"
            >
              {copied ? <Check className="w-3.5 h-3.5 text-emerald-700" /> : <Copy className="w-3.5 h-3.5" />}
              {copied ? "Copied" : "Copy link"}
            </button>
          </div>
        </div>
        <button
          type="button"
          onClick={handleDismiss}
          aria-label="Dismiss browser tip"
          className="h-8 w-8 shrink-0 rounded-full bg-white/15 hover:bg-white/25 flex items-center justify-center text-white"
        >
          <X className="w-4 h-4" />
        </button>
      </div>
    </div>
  );
}
