import type { CapacitorConfig } from "@capacitor/cli";

const config: CapacitorConfig = {
  appId: "org.thegoodsort.app",
  appName: "The Good Sort",
  webDir: "out",
  server: {
    iosScheme: "capacitor",
    androidScheme: "https",
  },
  ios: {
    scheme: "TheGoodSort",
    contentInset: "automatic",
    backgroundColor: "#226b91",
    preferredContentMode: "mobile",
    allowsLinkPreview: false,
  },
  plugins: {
    StatusBar: {
      overlaysWebView: true,
      style: "DARK",
      backgroundColor: "#226b91",
    },
  },
};

export default config;
