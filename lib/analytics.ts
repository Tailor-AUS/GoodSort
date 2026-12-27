import { apiUrl, CAMPAIGN_LOGGED_KEY, persistCampaignFromUrl } from "./config.ts";

/**
 * The funnel we can actually measure. Must stay in step with the server
 * allowlist in `Program.cs` — an event missing from either side is dropped
 * silently, with no error on the client and a bare 400 on the server that the
 * client discards.
 *
 * Scanning is the product's core action and the thing the launch bonus pays
 * for, so it is instrumented from camera to credit. `first_scan_credited` is
 * the activation metric.
 */
export const TRACKED_EVENTS = [
  "landing_viewed",
  "suburb_page_viewed",
  "map_viewed",
  "waitlist_cta",
  "scan_camera_opened",
  "scan_captured",
  "scan_credited",
  "first_scan_credited",
  "otp_sent",
  "otp_verified",
  "household_joined",
  "payout_details_saved",
  "bag_tagged",
  "flyer_printed",
  "invite_whatsapp",
  "invite_sms",
  "invite_share",
  "invite_landed",
  "campaign_landed",
  "suburb_picked",
  "bin_day_looked_up",
  "points_swap_voted",
  "cash_payout_selected",
  "camera_denied",
  "scan_vision_ok",
  "scan_vision_empty",
  "scan_vision_error",
  "scan_barcode_ok",
  "onboard_viewed",
  "sort_dashboard_viewed",
] as const;

export type TrackedEvent = (typeof TRACKED_EVENTS)[number];

const ALLOWED = new Set<string>(TRACKED_EVENTS);

/** First-party waitlist funnel. No third-party tracker. No email or address. */
export function track(name: string, props?: { suburb?: string | null; path?: string | null }) {
  if (typeof window === "undefined") return;
  if (!ALLOWED.has(name)) {
    // Silently dropping an unknown name is how instrumentation quietly rots:
    // the call looks fine, nothing throws, and the event simply never exists.
    // Keep the production behaviour, but make it obvious while developing.
    if (process.env.NODE_ENV !== "production") {
      console.warn(`[analytics] "${name}" is not in TRACKED_EVENTS — event dropped. Add it here AND to the server allowlist in Program.cs.`);
    }
    return;
  }
  let suburb = props?.suburb ?? null;
  try {
    suburb = suburb ?? sessionStorage.getItem("goodsort_suburb_hint");
  } catch { /* ignore */ }
  const customPath =
    typeof props?.path === "string" &&
    props.path.startsWith("/") &&
    !props.path.startsWith("//") &&
    !/[?#@\s]/.test(props.path)
      ? props.path
      : null;
  const body = JSON.stringify({
    name,
    suburb,
    path: customPath ?? window.location.pathname,
  });
  fetch(apiUrl("/api/growth/events"), {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body,
    keepalive: true,
  }).catch(() => {});
}

/**
 * Records a PII-free campaign or printed-flyer landing (?src=st-lizzies, ?src=flyer-moorooka)
 * once per session per source slug, using the clean virtual path `/c/<slug>`.
 */
export function trackCampaignLanding(suburb?: string | null): string | undefined {
  if (typeof window === "undefined") return undefined;
  const src = persistCampaignFromUrl();
  if (!src) return undefined;
  try {
    const prev = sessionStorage.getItem(CAMPAIGN_LOGGED_KEY);
    if (prev === src) return src;
    sessionStorage.setItem(CAMPAIGN_LOGGED_KEY, src);
  } catch {
    /* sessionStorage blocked — still record the landing */
  }
  track("campaign_landed", { suburb: suburb ?? null, path: `/c/${src}` });
  return src;
}
