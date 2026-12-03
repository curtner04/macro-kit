// Macro Kit Pro key delivery: a Cloudflare Worker between Stripe and the buyer.
//
//   POST /stripe-webhook   Stripe calls this when a checkout completes. The key is made, emailed to the buyer
//                          (when an email service is set up) and written on the payment in Stripe as metadata.
//   GET  /key?session_id=  The thank-you page asks for the key of the checkout it came from, and shows it.
//
// Nothing is stored here. A key is made from the checkout itself (serial from the checkout id, issue date from when it
// was paid, name from the buyer), so the webhook and the thank-you page always make the same key for one purchase.
// Settings are in wrangler.toml and secrets (see README.md in this folder).

import { makeSigner, serialFor } from "./license.js";

const STRIPE_API = "https://api.stripe.com/v1";

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);
    try {
      if (url.pathname === "/stripe-webhook" && request.method === "POST") return await webhook(request, env);
      if (url.pathname === "/key") {
        if (request.method === "OPTIONS") return cors(env, request, new Response(null, { status: 204 }));
        if (request.method === "GET") return cors(env, request, await keyForPage(url, env));
      }
      return new Response("Not found", { status: 404 });
    } catch (error) {
      console.error(error && error.stack ? error.stack : String(error));
      return json({ error: "Something went wrong making your key. Email support and you'll get it by hand." }, 500);
    }
  },
};

// ---- Thank-you page ----

export async function keyForPage(url, env) {
  const sessionId = url.searchParams.get("session_id") || "";
  if (!/^cs_(test|live)_[A-Za-z0-9]{10,200}$/.test(sessionId)) return json({ error: "That isn't a checkout link." }, 400);
  const session = await stripe(env, "GET", "/checkout/sessions/" + encodeURIComponent(sessionId));
  if (session.error) return json({ error: "That checkout wasn't found." }, 404);
  const problem = notForPro(session, env);
  if (problem) return json({ error: problem }, 404);
  if (session.payment_status !== "paid") return json({ pending: true });
  const made = await keyFor(session, env);
  return json({ key: made.key, serial: made.serial, email: buyerEmail(session) });
}

// ---- Stripe webhook ----

export async function webhook(request, env) {
  const body = await request.text();
  const ok = await verifyStripeSignature(body, request.headers.get("Stripe-Signature"), env.STRIPE_WEBHOOK_SECRET);
  if (!ok) return new Response("Bad signature", { status: 400 });
  const event = JSON.parse(body);
  const handled = ["checkout.session.completed", "checkout.session.async_payment_succeeded"];
  if (!handled.includes(event.type)) return json({ ignored: event.type });
  const session = event.data.object;
  if (notForPro(session, env)) return json({ ignored: "not a Pro checkout" });
  if (session.payment_status !== "paid") return json({ waiting: "payment not finished" });

  const made = await keyFor(session, env);
  const paymentIntent = typeof session.payment_intent === "string" ? session.payment_intent : session.payment_intent && session.payment_intent.id;
  let emailedAt = "";
  if (paymentIntent) {
    const pi = await stripe(env, "GET", "/payment_intents/" + encodeURIComponent(paymentIntent));
    emailedAt = (pi.metadata && pi.metadata.mk_key_emailed) || "";
  }
  const alreadyEmailed = emailedAt !== "";
  let emailed = alreadyEmailed;
  const to = buyerEmail(session);
  if (!alreadyEmailed && to && emailReady(env)) {
    await sendKeyEmail(env, to, session.customer_details && session.customer_details.name, made.key);
    emailed = true;
  }
  if (paymentIntent) {
    const metadata = { mk_serial: String(made.serial), mk_key: made.key };
    if (emailed) metadata.mk_key_emailed = emailedAt || new Date().toISOString();
    await stripe(env, "POST", "/payment_intents/" + encodeURIComponent(paymentIntent), { metadata });
  }
  return json({ serial: made.serial, emailed });
}

/** Stripe's v1 signature: HMAC-SHA256 of "timestamp.body", within five minutes. */
export async function verifyStripeSignature(body, header, secret, nowSeconds = Math.floor(Date.now() / 1000)) {
  if (!header || !secret) return false;
  let timestamp = null;
  const signatures = [];
  for (const part of header.split(",")) {
    const [k, v] = part.split("=", 2).map((s) => (s || "").trim());
    if (k === "t") timestamp = v;
    else if (k === "v1") signatures.push(v);
  }
  if (!timestamp || !/^\d+$/.test(timestamp) || signatures.length === 0) return false;
  if (Math.abs(nowSeconds - Number(timestamp)) > 300) return false;
  const key = await crypto.subtle.importKey("raw", new TextEncoder().encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const mac = new Uint8Array(await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(timestamp + "." + body)));
  const expected = Array.from(mac, (b) => b.toString(16).padStart(2, "0")).join("");
  return signatures.some((s) => timingSafeEqual(s, expected));
}

function timingSafeEqual(a, b) {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}

// ---- The key for one checkout ----

let signerCache = null;

async function signer(env) {
  if (!signerCache || signerCache.secret !== env.LICENSE_SIGNING_SECRET) {
    signerCache = { secret: env.LICENSE_SIGNING_SECRET, promise: makeSigner(env.LICENSE_SIGNING_SECRET, env.LICENSE_PUBLIC_KEY || undefined) };
  }
  return signerCache.promise;
}

export async function keyFor(session, env) {
  const serial = await serialFor(session.id);
  const issued = new Date((session.created || Math.floor(Date.now() / 1000)) * 1000);
  const name = (session.customer_details && session.customer_details.name) || "";
  const key = await (await signer(env)).key(serial, issued, name);
  return { serial, key };
}

/** Null when the checkout is for Macro Kit Pro; otherwise why not. PAYMENT_LINK_ID, when set, must match. */
export function notForPro(session, env) {
  if (!session || session.object !== "checkout.session") return "That isn't a checkout.";
  if (session.mode !== "payment") return "That checkout isn't for Macro Kit Pro.";
  if (env.PAYMENT_LINK_ID && session.payment_link !== env.PAYMENT_LINK_ID) return "That checkout isn't for Macro Kit Pro.";
  return null;
}

function buyerEmail(session) {
  return (session.customer_details && session.customer_details.email) || session.customer_email || "";
}

// ---- Email ----

export function emailReady(env) {
  return !!(env.EMAIL_FROM && ((env.EMAIL_PROVIDER === "resend" && env.RESEND_API_KEY) || (env.EMAIL_PROVIDER === "brevo" && env.BREVO_API_KEY)));
}

export function keyEmail(name, key) {
  const hello = name ? "Hi " + name.split(/\s+/)[0] + "," : "Hi,";
  const text = [
    hello,
    "",
    "Thank you for buying Macro Kit Pro! Here is your license key:",
    "",
    key,
    "",
    "To switch Pro on:",
    "1. Open Macro Kit. If you don't have it yet: https://github.com/curtner04/macro-kit-downloads/releases/latest/download/MK-Setup.exe",
    "2. Go to Settings > About > Enter license key.",
    "3. Paste the key. Conditions, schedules and picture steps switch on straight away.",
    "",
    "Keep this email: the key works on your PCs for good, and it's checked offline.",
    "Questions or a refund: just reply to this email.",
  ].join("\n");
  const esc = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
  const html =
    "<p>" + esc(hello) + "</p>" +
    "<p>Thank you for buying Macro Kit Pro! Here is your license key:</p>" +
    '<p style="font:16px/1.5 Consolas,monospace;padding:12px;border:1px solid #dfe3ea;border-radius:8px;word-break:break-all">' + esc(key) + "</p>" +
    "<p>To switch Pro on:</p><ol>" +
    '<li>Open Macro Kit. If you don\'t have it yet, <a href="https://github.com/curtner04/macro-kit-downloads/releases/latest/download/MK-Setup.exe">download it here</a>.</li>' +
    "<li>Go to <b>Settings → About → Enter license key</b>.</li>" +
    "<li>Paste the key. Conditions, schedules and picture steps switch on straight away.</li></ol>" +
    "<p>Keep this email: the key works on your PCs for good, and it's checked offline. Questions or a refund: just reply to this email.</p>";
  return { subject: "Your Macro Kit Pro license key", text, html };
}

async function sendKeyEmail(env, to, name, key) {
  const mail = keyEmail(name, key);
  const bcc = env.EMAIL_BCC ? [env.EMAIL_BCC] : [];
  const replyTo = env.EMAIL_REPLY_TO || env.EMAIL_FROM;
  let response;
  if (env.EMAIL_PROVIDER === "resend") {
    response = await fetch("https://api.resend.com/emails", {
      method: "POST",
      headers: { Authorization: "Bearer " + env.RESEND_API_KEY, "Content-Type": "application/json" },
      body: JSON.stringify({ from: env.EMAIL_FROM, to: [to], bcc, reply_to: replyTo, subject: mail.subject, text: mail.text, html: mail.html }),
    });
  } else {
    response = await fetch("https://api.brevo.com/v3/smtp/email", {
      method: "POST",
      headers: { "api-key": env.BREVO_API_KEY, "Content-Type": "application/json", Accept: "application/json" },
      body: JSON.stringify({
        sender: { email: env.EMAIL_FROM, name: env.EMAIL_FROM_NAME || "Macro Kit" },
        to: [{ email: to }],
        bcc: bcc.length ? bcc.map((email) => ({ email })) : undefined,
        replyTo: { email: replyTo },
        subject: mail.subject,
        textContent: mail.text,
        htmlContent: mail.html,
      }),
    });
  }
  if (!response.ok) throw new Error("Email failed (" + response.status + "): " + (await response.text()).slice(0, 300));
}

// ---- Stripe and HTTP helpers ----

export function formEncode(value, prefix = "", out = []) {
  for (const [k, v] of Object.entries(value)) {
    const name = prefix ? prefix + "[" + k + "]" : k;
    if (v !== null && typeof v === "object") formEncode(v, name, out);
    else if (v !== undefined) out.push(encodeURIComponent(name) + "=" + encodeURIComponent(String(v)));
  }
  return out.join("&");
}

async function stripe(env, method, path, form) {
  const response = await fetch(STRIPE_API + path, {
    method,
    headers: Object.assign(
      { Authorization: "Bearer " + env.STRIPE_SECRET_KEY },
      form ? { "Content-Type": "application/x-www-form-urlencoded" } : {}
    ),
    body: form ? formEncode(form) : undefined,
  });
  const data = await response.json();
  if (!response.ok && !(response.status === 404 && method === "GET")) {
    throw new Error("Stripe " + method + " " + path + " failed (" + response.status + "): " + JSON.stringify(data.error || data).slice(0, 300));
  }
  return data;
}

function json(value, status = 200) {
  return new Response(JSON.stringify(value), { status, headers: { "Content-Type": "application/json", "Cache-Control": "no-store" } });
}

function cors(env, request, response) {
  const allowed = (env.ALLOWED_ORIGIN || "https://curtner04.github.io").split(",").map((s) => s.trim());
  const origin = request.headers.get("Origin");
  if (origin && allowed.includes(origin)) {
    response.headers.set("Access-Control-Allow-Origin", origin);
    response.headers.set("Access-Control-Allow-Methods", "GET, OPTIONS");
    response.headers.set("Vary", "Origin");
  }
  return response;
}
