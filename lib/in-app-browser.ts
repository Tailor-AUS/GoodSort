export interface InAppBrowserInfo {
  isInApp: boolean;
  appName: "Instagram" | "Facebook" | "TikTok" | "LinkedIn" | "Snapchat" | null;
  isIos: boolean;
  isAndroid: boolean;
}

/**
 * Detects embedded social-app WebViews (Instagram, Facebook, TikTok, LinkedIn,
 * Snapchat) where camera permissions (`getUserMedia`) and persistent storage
 * frequently break or reset between taps.
 */
export function detectInAppBrowser(userAgent: string): InAppBrowserInfo {
  const ua = userAgent || "";
  const isIos = /iPhone|iPad|iPod/i.test(ua);
  const isAndroid = /Android/i.test(ua);

  if (/Instagram/i.test(ua)) {
    return { isInApp: true, appName: "Instagram", isIos, isAndroid };
  }
  if (/FBAN|FBAV|FBIOS|FB_IAB/i.test(ua)) {
    return { isInApp: true, appName: "Facebook", isIos, isAndroid };
  }
  if (/TikTok|BytedanceWebview|musical_ly/i.test(ua)) {
    return { isInApp: true, appName: "TikTok", isIos, isAndroid };
  }
  if (/LinkedInApp/i.test(ua)) {
    return { isInApp: true, appName: "LinkedIn", isIos, isAndroid };
  }
  if (/Snapchat/i.test(ua)) {
    return { isInApp: true, appName: "Snapchat", isIos, isAndroid };
  }

  return { isInApp: false, appName: null, isIos, isAndroid };
}

/**
 * Builds an Android Chrome Intent URI strictly for valid https:// URLs so
 * visitors tapping from Instagram/Facebook/TikTok on Android can escape straight
 * into Chrome. Returns null for non-https, malformed, or unsafe URLs.
 */
export function buildAndroidChromeIntentUrl(currentUrl: string): string | null {
  if (!currentUrl || typeof currentUrl !== "string") return null;
  try {
    const parsed = new URL(currentUrl);
    if (parsed.protocol !== "https:") return null;
    if (!parsed.host) return null;
    return `intent://${parsed.host}${parsed.pathname}${parsed.search}#Intent;scheme=https;package=com.android.chrome;end`;
  } catch {
    return null;
  }
}
