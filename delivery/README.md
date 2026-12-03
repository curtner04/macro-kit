# Pro key delivery

A small Cloudflare Worker that gives a Macro Kit Pro buyer their license key the moment they pay, instead of "within 24 hours".

- **Thank-you page.** Stripe sends the buyer to `thanks.html?session_id=…`. The page asks the Worker for the key of that
  checkout and shows it with a **Copy key** button. The Worker reads the checkout from Stripe and only answers for a paid
  checkout from the Pro payment link.
- **Email (optional).** Stripe also calls the Worker's webhook. The Worker emails the key once (through Resend or Brevo)
  and writes `mk_serial`, `mk_key` and `mk_key_emailed` on the payment in Stripe, so you can look a key up from the
  dashboard (Payments › the payment › Metadata), for example to withdraw it after a refund.

Nothing is stored in the Worker. A key is made from the checkout itself: the serial from the checkout id (always 1,000,000
or more, so it never meets the small serials of keys sent by hand), the issue date from when the checkout was created,
and the name the buyer gave. The webhook and the page therefore always make the same key for one purchase.
`license.js` makes keys byte for byte like `src/Core/License.cs`; `tests/ProTests.cs` and `test/vector.js` share one
key, so the two can't drift apart.

## Tests

```
cd delivery
node --test
```

Node 20 or newer. Stripe and the email service are faked, so nothing goes online. `tests\Test.ps1` runs these too
when Node is installed.

## Setting it up (once)

1. **Cloudflare.** Make a free Cloudflare account, then in this folder: `npx wrangler login` and `npx wrangler deploy`.
   It prints the Worker's address, such as `https://macro-kit-keys.<you>.workers.dev`.
2. **Secrets.** `npx wrangler secret put LICENSE_SIGNING_SECRET` and paste the same 64-character secret your key
   generator signs with. The Worker refuses to make keys if it doesn't match the public key built into Macro Kit.
3. **Stripe key.** In Stripe › Developers › API keys, create a *restricted key* with **Checkout Sessions: Read** and
   **PaymentIntents: Write**. `npx wrangler secret put STRIPE_SECRET_KEY` and paste it.
4. **Webhook.** In Stripe › Developers › Webhooks, add an endpoint `https://<worker>/stripe-webhook` for the events
   `checkout.session.completed` and `checkout.session.async_payment_succeeded`. Copy its signing secret (`whsec_…`):
   `npx wrangler secret put STRIPE_WEBHOOK_SECRET`.
5. **Payment link.** Edit the Pro payment link › *After payment* › *Don't show confirmation page* › redirect to
   `https://curtner04.github.io/macro-kit/thanks.html?session_id={CHECKOUT_SESSION_ID}`. Put the link's id
   (`plink_…`) in `PAYMENT_LINK_ID` in `wrangler.toml` and deploy again.
6. **Website.** In `docs/thanks.html` set `KEY_SERVICE_URL` to the Worker's address; in `docs/index.html` set
   `INSTANT_KEYS = true`.
7. **Email (optional, can come later).** Without it, buyers get the key on the thank-you page and you can still email
   keys by hand from the Stripe metadata. With it: Resend needs a domain you own (from about $10 a year); set
   `EMAIL_PROVIDER = "resend"`, `EMAIL_FROM` to an address on that domain, and the `RESEND_API_KEY` secret. Brevo works
   without a domain, but it rewrites a Gmail sender to one of its own addresses and warns that such mail often lands in
   spam. Then set `KEY_EMAILS = true` in `docs/thanks.html`.

Try it with a test-mode payment link first (`cs_test_…` checkouts work the same way), then switch to the live keys.
