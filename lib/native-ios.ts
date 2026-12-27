// Safe Capacitor native iOS bridge (no-op on standard web browsers & SSR).
// Enables Apple Liquid Glass status bar styling and native iPhone Taptic Engine haptics
// when running inside the Capacitor iOS wrapper (org.thegoodsort.app).

export type NativeHapticKind = "light" | "success" | "warning";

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
