# The Good Sort — Apple iOS App & TestFlight Submission Runbook

The Good Sort iOS app (`org.thegoodsort.app`) wraps the static Next.js production export (`out/`) in a native **Capacitor iOS** (`WKWebView`) binary with Apple Liquid Glass status-bar chrome, native Taptic Engine haptics, iOS 17+/18+ `PrivacyInfo.xcprivacy` manifest, App Store permission strings, Universal Links (`applinks:thegoodsort.org`), and production API CORS (`capacitor://localhost`).

## Prerequisites (macOS + Apple Developer Account)
1. **Apple Developer Program** membership (99 USD/yr) under **Tailor Intelligence Pty Ltd** (D-U-N-S verified).
2. **Xcode 16+** installed on a Mac (Capacitor 9 uses Swift Package Manager via `CapApp-SPM`, so CocoaPods is not required).
3. **Static Route & Universal Link Handling:** `GoodSortBridgeViewController` (`ios/App/App/CapacitorView.swift`) resolves Next.js extensionless static HTML routes (`/sort` → `sort.html`, `/brisbane/moorooka` → `brisbane/moorooka.html`), and `NativeIosBridge` handles `App.getLaunchUrl()` and `appUrlOpen` Universal Links via `@capacitor/app`.
4. **App Store Connect:** Create an App record with Bundle ID `org.thegoodsort.app`, name **The Good Sort**, primary language **English (Australia)**, category **Utilities / Lifestyle**.

## One-Time Team ID Wire-Up (Universal Links)
1. Find your 10-character Apple Developer **Team ID** at `developer.apple.com/account` → *Membership details*.
2. Replace `REPLACE_WITH_APPLE_TEAM_ID` in `public/.well-known/apple-app-site-association.json` with your Team ID and deploy `main` so `https://thegoodsort.org/.well-known/apple-app-site-association` serves your signed Team ID with `Content-Type: application/json` (via the SWA rewrite rule).

## Build, Sync & Upload to TestFlight (10 Minutes on macOS)
```bash
git pull origin main
npm ci
npm run ios:sync     # Builds Next.js static export with prod API URL + syncs ios/App & CapApp-SPM
npm run ios:open     # Opens ios/App/App.xcodeproj in Xcode
```

Inside Xcode:
1. Select the **App** target → **Signing & Capabilities**:
   - Check **Automatically manage signing**, choose your **Tailor Intelligence Pty Ltd** Team, and confirm Bundle Identifier is `org.thegoodsort.app`.
   - Confirm **Associated Domains** shows `applinks:thegoodsort.org` and `webcredentials:thegoodsort.org` (wired via `App.entitlements`).
2. Confirm **AppIcon** in `Assets.xcassets` displays the opaque 1024×1024 icon (zero alpha channel).
3. Select **Any iOS Device (arm64)** as build destination → **Product → Archive**.
4. In Organizer, click **Distribute App → App Store Connect → Upload**.
5. Wait ~5–10 minutes for Apple processing, then add internal/external testers in **App Store Connect → TestFlight** (`ITSAppUsesNonExemptEncryption` is already set to `false` in `Info.plist`, so export compliance auto-clears).

## App Store Review Notes (Ready to Paste)
- **What the app does:** Lets Brisbane households scan eligible Queensland drink containers (150mL–3L cans, plastic bottles, poppers, and glass wine/spirit bottles), sort them into 4 household bags, and earn an 8¢ private sorting credit once their suburb reaches 1,000 containers for a local pickup run.
- **Account / Login:** Passwordless 6-digit email OTP (no third-party social login required). Provide a dedicated Apple Reviewer test email or note that any email receives an instant 6-digit code.
- **Permissions:**
  - *Camera:* Photographs and barcode-scans drink containers.
  - *Photo Library:* Optional gallery upload fallback when not using live camera.
  - *Location (When In Use):* Only requested when scanning at an unattended public bin QR or when an approved Runner drives a pickup route.
- **Account Deletion (Guideline 5.1.1(v)):** Supported in-app under **Profile → Delete account** (`DELETE /api/profiles/{id}`).
- **Privacy Policy & Support:** `https://thegoodsort.org/privacy` · `hello@thegoodsort.org`.
