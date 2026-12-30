import QRCode from "qrcode";

const STORY_WIDTH = 1080;
const STORY_HEIGHT = 1920;

/**
 * Ensures Story card QR links carry `utm_source=ig-story` while preserving any
 * existing `?r=`, `?suburb=`, `?day=`, or explicit `src` / `utm_source` parameter.
 */
export function buildStoryReferralUrl(baseUrl: string): string {
  const fallback = "https://thegoodsort.org/go?utm_source=ig-story";
  try {
    const parsed = new URL(baseUrl || "https://thegoodsort.org");
    if (parsed.protocol !== "https:" && parsed.protocol !== "http:") {
      return fallback;
    }
    if (!parsed.searchParams.has("src") && !parsed.searchParams.has("utm_source")) {
      parsed.searchParams.set("utm_source", "ig-story");
    }
    return parsed.toString();
  } catch {
    return fallback;
  }
}

function drawRoundedRect(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  w: number,
  h: number,
  r: number,
) {
  ctx.beginPath();
  ctx.moveTo(x + r, y);
  ctx.lineTo(x + w - r, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + r);
  ctx.lineTo(x + w, y + h - r);
  ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
  ctx.lineTo(x + r, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - r);
  ctx.lineTo(x, y + r);
  ctx.quadraticCurveTo(x, y, x + r, y);
  ctx.closePath();
}

function loadImage(src: string): Promise<HTMLImageElement> {
  return new Promise((resolve, reject) => {
    const img = new Image();
    img.onload = () => resolve(img);
    img.onerror = reject;
    img.src = src;
  });
}

/**
 * Renders a 9:16 (1080x1920) PNG share card ready for Instagram Stories,
 * WhatsApp Status, or Facebook Stories with a scannable referral QR code.
 */
export async function renderStoryCardPng(opts: {
  url: string;
  suburb?: string | null;
  containers?: number;
  creditCents?: number;
}): Promise<Blob> {
  const targetUrl = buildStoryReferralUrl(opts.url);
  const qrDataUrl = await QRCode.toDataURL(targetUrl, {
    width: 460,
    margin: 3,
    errorCorrectionLevel: "M",
    color: { dark: "#0f172a", light: "#ffffff" },
  });
  const qrImg = await loadImage(qrDataUrl);

  const canvas = document.createElement("canvas");
  canvas.width = STORY_WIDTH;
  canvas.height = STORY_HEIGHT;
  const ctx = canvas.getContext("2d");
  if (!ctx) throw new Error("Canvas 2D unavailable");

  // Deep Brisbane emerald / teal gradient backdrop
  const bg = ctx.createLinearGradient(0, 0, STORY_WIDTH, STORY_HEIGHT);
  bg.addColorStop(0, "#0b2a38");
  bg.addColorStop(0.45, "#0d4a44");
  bg.addColorStop(1, "#072019");
  ctx.fillStyle = bg;
  ctx.fillRect(0, 0, STORY_WIDTH, STORY_HEIGHT);

  // Soft glowing ambient orbs
  const orb1 = ctx.createRadialGradient(220, 320, 40, 220, 320, 420);
  orb1.addColorStop(0, "rgba(52, 211, 153, 0.32)");
  orb1.addColorStop(1, "rgba(52, 211, 153, 0)");
  ctx.fillStyle = orb1;
  ctx.fillRect(0, 0, STORY_WIDTH, STORY_HEIGHT);

  const orb2 = ctx.createRadialGradient(880, 1480, 40, 880, 1480, 460);
  orb2.addColorStop(0, "rgba(45, 212, 191, 0.25)");
  orb2.addColorStop(1, "rgba(45, 212, 191, 0)");
  ctx.fillStyle = orb2;
  ctx.fillRect(0, 0, STORY_WIDTH, STORY_HEIGHT);

  // Top brand pill
  drawRoundedRect(ctx, 290, 136, 500, 74, 37);
  ctx.fillStyle = "rgba(255, 255, 255, 0.14)";
  ctx.fill();
  ctx.strokeStyle = "rgba(255, 255, 255, 0.38)";
  ctx.lineWidth = 2;
  ctx.stroke();

  ctx.fillStyle = "#ffffff";
  ctx.font = "700 32px system-ui, -apple-system, sans-serif";
  ctx.textAlign = "center";
  ctx.textBaseline = "middle";
  ctx.fillText("thegoodsort.org · Brisbane", STORY_WIDTH / 2, 174);

  // Main headline
  const suburb = opts.suburb?.trim();
  ctx.fillStyle = "#ffffff";
  ctx.font = "800 84px system-ui, -apple-system, sans-serif";
  if (suburb) {
    ctx.fillText(`Sorting in`, STORY_WIDTH / 2, 330);
    ctx.fillStyle = "#6ee7b7";
    ctx.fillText(`${suburb}.`, STORY_WIDTH / 2, 430);
  } else {
    ctx.fillText("Skip the Saturday", STORY_WIDTH / 2, 330);
    ctx.fillStyle = "#6ee7b7";
    ctx.fillText("depot queue.", STORY_WIDTH / 2, 430);
  }

  // Stats pill
  const containers = opts.containers ?? 0;
  const creditCents = opts.creditCents;
  const statLabel =
    containers > 0 && typeof creditCents === "number" && creditCents > 0
      ? `${containers.toLocaleString()} cans · $${(creditCents / 100).toFixed(2)} credit`
      : containers > 0
        ? `${containers.toLocaleString()} cans scanned · 10¢ each`
        : "10¢ sorting credit per eligible can";

  drawRoundedRect(ctx, 170, 520, 740, 88, 44);
  ctx.fillStyle = "rgba(16, 185, 129, 0.28)";
  ctx.fill();
  ctx.strokeStyle = "rgba(167, 243, 208, 0.65)";
  ctx.lineWidth = 2.5;
  ctx.stroke();

  ctx.fillStyle = "#ecfdf5";
  ctx.font = "800 38px system-ui, -apple-system, sans-serif";
  ctx.fillText(statLabel, STORY_WIDTH / 2, 566);

  // 3 concise value bullets card
  drawRoundedRect(ctx, 100, 668, 880, 310, 42);
  ctx.fillStyle = "rgba(255, 255, 255, 0.10)";
  ctx.fill();
  ctx.strokeStyle = "rgba(255, 255, 255, 0.28)";
  ctx.lineWidth = 2;
  ctx.stroke();

  ctx.textAlign = "left";
  ctx.fillStyle = "#ffffff";
  ctx.font = "600 34px system-ui, -apple-system, sans-serif";
  const bullets = [
    "•  Scan 150mL–3L cans, bottles & QLD wine glass",
    "•  Sort into 4 household bags at home",
    "•  Opt in when full — Runner collects within 3 km",
  ];
  bullets.forEach((line, idx) => {
    ctx.fillText(line, 152, 752 + idx * 78);
  });

  // White QR card
  drawRoundedRect(ctx, 210, 1050, 660, 620, 48);
  ctx.fillStyle = "#ffffff";
  ctx.fill();
  ctx.drawImage(qrImg, 310, 1106, 460, 460);

  ctx.textAlign = "center";
  ctx.fillStyle = "#0f172a";
  ctx.font = "800 34px system-ui, -apple-system, sans-serif";
  ctx.fillText("Scan QR or tap link sticker", STORY_WIDTH / 2, 1612);

  // Honest footer
  ctx.fillStyle = "rgba(236, 253, 245, 0.85)";
  ctx.font = "500 24px system-ui, -apple-system, sans-serif";
  ctx.fillText(
    "10¢ private sorting credit paid after pickup & depot verification",
    STORY_WIDTH / 2,
    1768,
  );
  ctx.fillStyle = "rgba(255, 255, 255, 0.65)";
  ctx.font = "500 22px system-ui, -apple-system, sans-serif";
  ctx.fillText("Not a Containers for Change refund point · Brisbane", STORY_WIDTH / 2, 1812);

  return new Promise<Blob>((resolve, reject) => {
    canvas.toBlob((blob) => {
      if (blob) resolve(blob);
      else reject(new Error("Could not encode Story PNG"));
    }, "image/png");
  });
}
