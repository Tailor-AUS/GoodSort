// Safe Capacitor native iOS bridge (no-op on standard web browsers & SSR).
// Enables Apple Liquid Glass status bar styling, native iPhone Taptic Engine haptics,
// Universal Link route dispatch, and native WebView detection inside org.thegoodsort.app.

import { sanitizeNextPath } from "./config.ts";

export type NativeHapticKind = "light" | "success" | "warning";

const ALLOWED_UNIVERSAL_LINK_HOSTS = new Set(["thegoodsort.org", "www.thegoodsort.org"]);
const HANDLED_LAUNCH_URL_KEY = "goodsort_handled_launch_url";

export function isNativeCapacitorApp(): boolean {
  if (typeof window === "undefined") return false;
  const protocol = window.location?.protocol;
  if (protocol === "capacitor:" || protocol === "ionic:") return true;
  const cap = (window as unknown as {
    Capacitor?: { isNativePlatform?: () => boolean };
  }).Capacitor;
  try {
    return Boolean(cap?.isNativePlatform?.());
  } catch {
    return false;
  }
}

export function isNativeIosApp(): boolean {
  if (typeof window === "undefined") return false;
  const cap = (window as unknown as {
    Capacitor?: { isNativePlatform?: () => boolean; getPlatform?: () => string };
  }).Capacitor;
  try {
    return Boolean(cap?.isNativePlatform?.() && cap?.getPlatform?.() === "ios");
  } catch {
    return false;
  }
}

/**
 * Validates an incoming Universal Link (https://thegoodsort.org/...) and returns the
 * safe internal app route (pathname + search + hash), or null if untrusted/invalid.
 */
export function resolveUniversalLinkPath(rawUrl: string | null | undefined): string | null {
  if (!rawUrl || /[\r\n\0]/.test(rawUrl)) return null;
  const trimmed = rawUrl.trim();
  let parsed: URL;
  try {
    parsed = new URL(trimmed);
  } catch {
    return null;
  }
  if (parsed.protocol !== "https:") return null;
  if (!ALLOWED_UNIVERSAL_LINK_HOSTS.has(parsed.hostname.toLowerCase())) return null;
  if (parsed.port !== "" || parsed.username !== "" || parsed.password !== "") return null;

  const rawPath = trimmed.replace(/^https:\/\/[^/?#]*/i, "").split(/[?#]/, 1)[0] ?? "";
  let decodedRawPath = rawPath;
  try {
    decodedRawPath = decodeURIComponent(rawPath);
  } catch {
    return null;
  }
  if (decodedRawPath.includes("\\") || decodedRawPath.split("/").includes("..")) return null;

  let decodedPath = parsed.pathname;
  try {
    decodedPath = decodeURIComponent(parsed.pathname);
  } catch {
    return null;
  }
  if (decodedPath.includes("\\") || decodedPath.split("/").includes("..")) return null;

  const candidate = `${parsed.pathname || "/"}${parsed.search}${parsed.hash}`;
  return sanitizeNextPath(candidate) ?? null;
}

export async function configureNativeIosChrome(): Promise<void> {
  if (!isNativeIosApp()) return;
  try {
    const { StatusBar, Style } = await import("@capacitor/status-bar");
    await StatusBar.setOverlaysWebView({ overlay: true });
    await StatusBar.setStyle({ style: Style.Dark });
  } catch {
    /* optional native polish */
  }
}

/**
 * Subscribes to cold-start (getLaunchUrl) and warm-start (appUrlOpen) Universal Links
 * inside the Capacitor shell and invokes onRoute with the validated internal path.
 */
export function subscribeNativeUniversalLinks(onRoute: (internalPath: string) => void): () => void {
  if (typeof window === "undefined") return () => {};
  const cap = (window as unknown as {
    Capacitor?: { isNativePlatform?: () => boolean };
  }).Capacitor;
  if (!cap?.isNativePlatform?.()) return () => {};

  let disposed = false;
  let removeHandle: (() => Promise<void> | void) | null = null;
  let lastTarget: string | null = null;
  let lastDispatchedAt = 0;

  const dispatchUrl = (rawUrl: string | undefined | null, isColdLaunch: boolean): void => {
    if (disposed || !rawUrl) return;
    const target = resolveUniversalLinkPath(rawUrl);
    if (!target) return;

    if (isColdLaunch) {
      try {
        if (sessionStorage.getItem(HANDLED_LAUNCH_URL_KEY) === rawUrl) return;
        sessionStorage.setItem(HANDLED_LAUNCH_URL_KEY, rawUrl);
      } catch {
        /* sessionStorage unavailable */
      }
    }

    const now = Date.now();
    if (lastTarget === target && now - lastDispatchedAt < 1500) return;

    const current = `${window.location.pathname}${window.location.search}${window.location.hash}`;
    if (target === current) return;

    lastTarget = target;
    lastDispatchedAt = now;
    onRoute(target);
  };

  void (async () => {
    try {
      const { App } = await import("@capacitor/app");
      if (disposed) return;

      const handle = await App.addListener("appUrlOpen", (event) => {
        dispatchUrl(event?.url, false);
      });
      if (disposed) {
        void handle.remove();
        return;
      }
      removeHandle = () => handle.remove();

      const launch = await App.getLaunchUrl();
      if (!disposed && launch?.url) {
        dispatchUrl(launch.url, true);
      }
    } catch {
      /* optional native universal link plugin */
    }
  })();

  return () => {
    disposed = true;
    if (removeHandle) {
      void removeHandle();
      removeHandle = null;
    }
  };
}

export async function triggerNativeHaptic(kind: NativeHapticKind = "light", webFallbackMs = 14): Promise<void> {
  if (isNativeIosApp()) {
    try {
      const { Haptics, ImpactStyle, NotificationType } = await import("@capacitor/haptics");
      if (kind === "success") {
        await Haptics.notification({ type: NotificationType.Success });
      } else if (kind === "warning") {
        await Haptics.notification({ type: NotificationType.Warning });
      } else {
        await Haptics.impact({ style: ImpactStyle.Light });
      }
      return;
    } catch {
      /* fall back below */
    }
  }
  if (typeof navigator !== "undefined" && typeof navigator.vibrate === "function") {
    try {
      navigator.vibrate(webFallbackMs);
    } catch {
      /* unsupported */
    }
  }
}
