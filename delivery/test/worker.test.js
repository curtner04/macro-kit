// Run with: node --test   (from the delivery folder). Stripe and the email service are faked; nothing goes online.
import test from "node:test";
import assert from "node:assert/strict";
import worker, { verifyStripeSignature, notForPro, formEncode, keyEmail, emailReady } from "../worker.js";
import { serialFor } from "../license.js";

const TEST_SECRET = "07".repeat(32);
const TEST_PUBLIC = "ea4a6c63e29c520abef5507b132ec5f9954776aebebe7b92421eea691446d22c";
const WEBHOOK_SECRET = "whsec_test";

function env(extra = {}) {
  return Object.assign({
    LICENSE_SIGNING_SECRET: TEST_SECRET,
    LICENSE_PUBLIC_KEY: TEST_PUBLIC,
    STRIPE_SECRET_KEY: "sk_test_x",
    STRIPE_WEBHOOK_SECRET: WEBHOOK_SECRET,
    PAYMENT_LINK_ID: "plink_pro",
    EMAIL_PROVIDER: "brevo",
    EMAIL_FROM: "seller@example.com",
    BREVO_API_KEY: "brevo_x",
  }, extra);
}

function session(extra = {}) {
  return Object.assign({
    id: "cs_test_abcdefghijklmnop",
    object: "checkout.session",
    mode: "payment",
    payment_status: "paid",
    payment_link: "plink_pro",
    payment_intent: "pi_123",
    created: Date.UTC(2026, 11, 3, 15, 0) / 1000,
    customer_details: { email: "buyer@example.com", name: "Ada Lovelace" },
  }, extra);
}

/** Fakes fetch for Stripe and the email service, and records every call. */
function fakeNetwork(sessions, piMetadata = {}) {
  const calls = [];
  const original = globalThis.fetch;
  globalThis.fetch = async (url, init = {}) => {
    calls.push({ url: String(url), method: init.method || "GET", body: init.body });
    const u = new URL(String(url));
    const reply = (value, status = 200) => new Response(JSON.stringify(value), { status });
    if (u.hostname === "api.stripe.com") {
      const m = u.pathname.match(/^\/v1\/checkout\/sessions\/(.+)$/);
      if (m) return sessions[decodeURIComponent(m[1])] ? reply(sessions[decodeURIComponent(m[1])]) : reply({ error: { message: "No such" } }, 404);
      if (u.pathname === "/v1/payment_intents/pi_123") {
        if ((init.method || "GET") === "POST") {
          for (const [k, v] of new URLSearchParams(init.body)) piMetadata[k.replace(/^metadata\[|\]$/g, "")] = v;
        }
        return reply({ id: "pi_123", metadata: piMetadata });
      }
    }
    if (u.hostname === "api.brevo.com" || u.hostname === "api.resend.com") return reply({ messageId: "m1" }, 201);
    throw new Error("Unexpected fetch " + url);
  };
  return { calls, piMetadata, restore: () => { globalThis.fetch = original; } };
}

async function signedWebhook(event, secret = WEBHOOK_SECRET, t = Math.floor(Date.now() / 1000)) {
  const body = JSON.stringify(event);
  const key = await crypto.subtle.importKey("raw", new TextEncoder().encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const mac = new Uint8Array(await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(t + "." + body)));
  const hex = Array.from(mac, (b) => b.toString(16).padStart(2, "0")).join("");
  return new Request("https://keys.example/stripe-webhook", { method: "POST", body, headers: { "Stripe-Signature": "t=" + t + ",v1=" + hex } });
}

test("Stripe signatures are checked, including the time window", async () => {
  const req = await signedWebhook({ type: "x" });
  const body = await req.clone().text();
  const header = req.headers.get("Stripe-Signature");
  assert.equal(await verifyStripeSignature(body, header, WEBHOOK_SECRET), true);
  assert.equal(await verifyStripeSignature(body + " ", header, WEBHOOK_SECRET), false, "changed body");
  assert.equal(await verifyStripeSignature(body, header, "whsec_other"), false, "other secret");
  assert.equal(await verifyStripeSignature(body, header, WEBHOOK_SECRET, Math.floor(Date.now() / 1000) + 1000), false, "too old");
  assert.equal(await verifyStripeSignature(body, null, WEBHOOK_SECRET), false);
  assert.equal(await verifyStripeSignature(body, "t=1", WEBHOOK_SECRET), false);
});

test("only the Pro payment link counts", () => {
  assert.equal(notForPro(session(), env()), null);
  assert.ok(notForPro(session({ payment_link: "plink_other" }), env()));
  assert.equal(notForPro(session({ payment_link: "plink_other" }), env({ PAYMENT_LINK_ID: "" })), null);
  assert.ok(notForPro(session({ mode: "subscription" }), env()));
  assert.ok(notForPro({ object: "charge" }, env()));
});

test("the thank-you page gets the key for a paid checkout", async () => {
  const net = fakeNetwork({ cs_test_abcdefghijklmnop: session() });
  try {
    const res = await worker.fetch(new Request("https://keys.example/key?session_id=cs_test_abcdefghijklmnop", { headers: { Origin: "https://curtner04.github.io" } }), env());
    assert.equal(res.status, 200);
    assert.equal(res.headers.get("Access-Control-Allow-Origin"), "https://curtner04.github.io");
    const data = await res.json();
    assert.match(data.key, /^MK1-/);
    assert.equal(data.serial, await serialFor("cs_test_abcdefghijklmnop"));
    assert.equal(data.email, "buyer@example.com");
    assert.equal(net.calls.length, 1, "only reads the checkout");
  } finally { net.restore(); }
});

test("the thank-you page waits for an unfinished payment and refuses other checkouts", async () => {
  const net = fakeNetwork({ cs_test_unpaid0000000: session({ id: "cs_test_unpaid0000000", payment_status: "unpaid" }), cs_test_other00000000: session({ id: "cs_test_other00000000", payment_link: "plink_x" }) });
  try {
    const get = (id) => worker.fetch(new Request("https://keys.example/key?session_id=" + id), env());
    assert.deepEqual(await (await get("cs_test_unpaid0000000")).json(), { pending: true });
    assert.equal((await get("cs_test_other00000000")).status, 404);
    assert.equal((await get("cs_test_missing000000")).status, 404);
    assert.equal((await get("nonsense")).status, 400);
    assert.equal((await get("")).status, 400);
  } finally { net.restore(); }
});

test("the webhook emails the key once, and records it on the payment", async () => {
  const net = fakeNetwork({});
  try {
    const event = { type: "checkout.session.completed", data: { object: session() } };
    const first = await worker.fetch(await signedWebhook(event), env());
    assert.equal(first.status, 200);
    assert.equal((await first.json()).emailed, true);
    const emails = net.calls.filter((c) => c.url.includes("brevo"));
    assert.equal(emails.length, 1);
    const sent = JSON.parse(emails[0].body);
    assert.equal(sent.to[0].email, "buyer@example.com");
    assert.match(sent.textContent, /MK1-/);
    assert.equal(net.piMetadata.mk_serial, String(await serialFor(session().id)));
    assert.match(net.piMetadata.mk_key, /^MK1-/);
    assert.ok(net.piMetadata.mk_key_emailed);

    // Stripe sends an event again when it isn't sure it arrived: no second email.
    await worker.fetch(await signedWebhook(event), env());
    assert.equal(net.calls.filter((c) => c.url.includes("brevo")).length, 1);
  } finally { net.restore(); }
});

test("the webhook makes the same key as the thank-you page", async () => {
  const net = fakeNetwork({ cs_test_abcdefghijklmnop: session() });
  try {
    await worker.fetch(await signedWebhook({ type: "checkout.session.completed", data: { object: session() } }), env());
    const page = await (await worker.fetch(new Request("https://keys.example/key?session_id=cs_test_abcdefghijklmnop"), env())).json();
    assert.equal(page.key, net.piMetadata.mk_key);
  } finally { net.restore(); }
});

test("the webhook refuses a bad signature and ignores other events", async () => {
  const net = fakeNetwork({});
  try {
    const bad = await worker.fetch(await signedWebhook({ type: "checkout.session.completed", data: { object: session() } }, "whsec_wrong"), env());
    assert.equal(bad.status, 400);
    const other = await worker.fetch(await signedWebhook({ type: "charge.refunded", data: { object: {} } }), env());
    assert.deepEqual(await other.json(), { ignored: "charge.refunded" });
    const unpaid = await worker.fetch(await signedWebhook({ type: "checkout.session.completed", data: { object: session({ payment_status: "unpaid" }) } }), env());
    assert.equal((await unpaid.json()).waiting, "payment not finished");
    assert.equal(net.calls.length, 0);
  } finally { net.restore(); }
});

test("without an email service the key is still recorded, and the page still shows it", async () => {
  const net = fakeNetwork({});
  try {
    const res = await worker.fetch(await signedWebhook({ type: "checkout.session.completed", data: { object: session() } }), env({ EMAIL_PROVIDER: "", BREVO_API_KEY: "" }));
    assert.equal((await res.json()).emailed, false);
    assert.match(net.piMetadata.mk_key, /^MK1-/);
    assert.equal(net.piMetadata.mk_key_emailed, undefined);
  } finally { net.restore(); }
});

test("a wrong signing secret fails loudly instead of making keys that don't work", async () => {
  const net = fakeNetwork({ cs_test_abcdefghijklmnop: session() });
  const quiet = console.error;
  console.error = () => {};
  try {
    const res = await worker.fetch(new Request("https://keys.example/key?session_id=cs_test_abcdefghijklmnop"), env({ LICENSE_SIGNING_SECRET: "08".repeat(32) }));
    assert.equal(res.status, 500);
  } finally { console.error = quiet; net.restore(); }
});

test("helpers", () => {
  assert.equal(formEncode({ metadata: { mk_serial: "5", mk_key: "MK1-A B" } }), "metadata%5Bmk_serial%5D=5&metadata%5Bmk_key%5D=MK1-A%20B");
  const mail = keyEmail("<b>Ada</b> Lovelace", "MK1-X");
  assert.match(mail.text, /^Hi <b>Ada<\/b>,/);
  assert.ok(mail.html.includes("Hi &lt;b&gt;Ada"), "names are escaped");
  assert.equal(emailReady({ EMAIL_PROVIDER: "resend", EMAIL_FROM: "a@b.c", RESEND_API_KEY: "k" }), true);
  assert.equal(emailReady({ EMAIL_PROVIDER: "resend", EMAIL_FROM: "a@b.c" }), false);
  assert.equal(emailReady({}), false);
});
