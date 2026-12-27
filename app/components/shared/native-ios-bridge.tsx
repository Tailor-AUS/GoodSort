"use client";

import { useEffect } from "react";
import { configureNativeIosChrome } from "@/lib/native-ios";

/** Initializes native iOS Liquid Glass status bar chrome when bundled via Capacitor. */
export function NativeIosBridge() {
  useEffect(() => {
    void configureNativeIosChrome();
  }, []);
  return null;
}
