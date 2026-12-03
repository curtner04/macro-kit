// Macro Kit Pro license keys, made the same way as src/Core/License.cs reads them.
// A key is "MK1-" and Crockford base32 of payload + Ed25519 signature, in dash-separated groups of eight.
// Payload: "MK", format 1, edition 1 (Pro), serial (int32 LE), issue day (uint16 LE, days since 2026-01-01),
// name length (1 byte) and the name in UTF-8 (at most 60 bytes). The signature covers DOMAIN + payload.
// Runs on Cloudflare Workers and on Node 20+ (both have Ed25519 in WebCrypto).

export const PREFIX = "MK1-";
export const MAX_NAME_BYTES = 60;
const DOMAIN = "Macro Kit license\n";
const ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
const EPOCH_MS = Date.UTC(2026, 0, 1);

// The public key built into Macro Kit (License.PublicKeys). A secret that doesn't match it is refused.
export const APP_PUBLIC_KEY_HEX = "9cb2523ce02ddb9bf7af5d8ec5f5a0340a5c0c8859c9b6437b5621bd9154e082";

// Serials made from a checkout start here, so they never meet the small serials of keys sent by hand.
export const FIRST_AUTOMATIC_SERIAL = 1000000;

const encoder = new TextEncoder();

export function fromHex(hex) {
  const clean = String(hex || "").trim().toLowerCase();
  if (!/^([0-9a-f]{2})*$/.test(clean)) throw new Error("Not hex.");
  const bytes = new Uint8Array(clean.length / 2);
  for (let i = 0; i < bytes.length; i++) bytes[i] = parseInt(clean.substr(i * 2, 2), 16);
  return bytes;
}

export function toHex(bytes) {
  return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
}

function fromBase64Url(text) {
  const b64 = text.replace(/-/g, "+").replace(/_/g, "/") + "===".slice((text.length + 3) % 4);
  const bin = atob(b64);
  return Uint8Array.from(bin, (c) => c.charCodeAt(0));
}

// Like License.FitName: drop control characters, trim, and cut whole characters until it fits.
export function fitName(name) {
  let chars = Array.from(String(name || "")).filter((ch) => !/[\u0000-\u001f\u007f-\u009f]/.test(ch));
  let clean = chars.join("").trim();
  chars = Array.from(clean);
  let bytes = encoder.encode(clean);
  while (bytes.length > MAX_NAME_BYTES && chars.length > 0) {
    chars.pop();
    bytes = encoder.encode(chars.join(""));
  }
  return bytes;
}

export function payload(serial, issued, name) {
  if (!Number.isInteger(serial) || serial < 1 || serial > 0x7fffffff) throw new RangeError("Serials run from 1 to 2147483647.");
  const day = Math.floor((Date.UTC(issued.getUTCFullYear(), issued.getUTCMonth(), issued.getUTCDate()) - EPOCH_MS) / 86400000);
  if (day < 0 || day > 0xffff) throw new RangeError("Issue date out of range.");
  const nameBytes = fitName(name);
  const out = new Uint8Array(11 + nameBytes.length);
  out[0] = 0x4d; // M
  out[1] = 0x4b; // K
  out[2] = 1;
  out[3] = 1;
  new DataView(out.buffer).setInt32(4, serial, true);
  new DataView(out.buffer).setUint16(8, day, true);
  out[10] = nameBytes.length;
  out.set(nameBytes, 11);
  return out;
}

export function signedMessage(payloadBytes) {
  const domain = encoder.encode(DOMAIN);
  const message = new Uint8Array(domain.length + payloadBytes.length);
  message.set(domain, 0);
  message.set(payloadBytes, domain.length);
  return message;
}

export function encode(data) {
  let text = "";
  let buffer = 0;
  let bits = 0;
  for (const b of data) {
    buffer = (buffer << 8) | b;
    bits += 8;
    while (bits >= 5) {
      text += ALPHABET[(buffer >> (bits - 5)) & 31];
      bits -= 5;
    }
    buffer &= (1 << bits) - 1;
  }
  if (bits > 0) text += ALPHABET[(buffer << (5 - bits)) & 31];
  return text;
}

export function format(raw) {
  const body = encode(raw);
  const groups = [];
  for (let i = 0; i < body.length; i += 8) groups.push(body.substring(i, i + 8));
  return PREFIX + groups.join("-");
}

// PKCS#8 wrapper for a raw 32-byte Ed25519 seed (RFC 8410).
function pkcs8(seed) {
  const head = fromHex("302e020100300506032b657004220420");
  const out = new Uint8Array(head.length + seed.length);
  out.set(head, 0);
  out.set(seed, head.length);
  return out;
}

/**
 * A signer for one secret seed (64 hex characters, the same secret the publisher's key generator uses).
 * expectedPublicHex guards against a wrong secret: keys it signed would never unlock Pro.
 */
export async function makeSigner(secretHex, expectedPublicHex = APP_PUBLIC_KEY_HEX) {
  const seed = fromHex(secretHex);
  if (seed.length !== 32) throw new Error("The signing secret must be 32 bytes (64 hex characters).");
  const key = await crypto.subtle.importKey("pkcs8", pkcs8(seed), { name: "Ed25519" }, true, ["sign"]);
  const jwk = await crypto.subtle.exportKey("jwk", key);
  const publicHex = toHex(fromBase64Url(jwk.x));
  if (expectedPublicHex && publicHex !== expectedPublicHex.toLowerCase()) {
    throw new Error("The signing secret does not match Macro Kit's public key (" + publicHex + ").");
  }
  return {
    publicHex,
    async key(serial, issued, name) {
      const p = payload(serial, issued, name);
      const signature = new Uint8Array(await crypto.subtle.sign({ name: "Ed25519" }, key, signedMessage(p)));
      const raw = new Uint8Array(p.length + signature.length);
      raw.set(p, 0);
      raw.set(signature, p.length);
      return format(raw);
    },
  };
}

/** A serial that is the same every time for one checkout, so the webhook and the thank-you page make the same key. */
export async function serialFor(checkoutSessionId) {
  const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", encoder.encode("Macro Kit serial\n" + checkoutSessionId)));
  const n = new DataView(digest.buffer).getUint32(0, false) % (0x7fffffff - FIRST_AUTOMATIC_SERIAL + 1);
  return FIRST_AUTOMATIC_SERIAL + n;
}
