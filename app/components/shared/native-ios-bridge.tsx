"use client";

import { useEffect } from "react";
import { useRouter } from "next/navigation";
import { persistWaitlistFromUrl } from "@/lib/config";
import { configureNativeIosChrome, subscribeNativeUniversalLinks } from "@/lib/native-ios";

/** Initializes native iOS Liquid Glass status bar chrome and Universal Link routing when bundled via Capacitor. */
export function NativeIosBridge() {
  const router = useRouter();

  useEffect(() => {
    void configureNativeIosChrome();
    return subscribeNativeUniversalLinks((internalPath) => {
      const qIdx = internalPath.indexOf("?");
      if (qIdx >= 0) {
        const hashIdx = internalPath.indexOf("#", qIdx);
        const search = hashIdx >= 0 ? internalPath.slice(qIdx, hashIdx) : internalPath.slice(qIdx);
        persistWaitlistFromUrl(search);
      }
      router.push(internalPath);
    });
  }, [router]);

  return null;
}
