// Run with: node --test   (from the delivery folder; Node 20 or newer)
import test from "node:test";
import assert from "node:assert/strict";
import { makeSigner, payload, fitName, serialFor, toHex, FIRST_AUTOMATIC_SERIAL, APP_PUBLIC_KEY_HEX } from "../license.js";

// The same test secret as tests\ProTests.cs (32 bytes of 7). Its keys never unlock the real Macro Kit.
const TEST_SECRET = "07".repeat(32);
const TEST_PUBLIC = "ea4a6c63e29c520abef5507b132ec5f9954776aebebe7b92421eea691446d22c";

// The same key as ProTests.AutomaticDeliveryMakesTheSameKeysAsTheApp. If this changes, keys from the website break.
export const SHARED_VECTOR = {
  serial: 1234567,
  issued: new Date(Date.UTC(2026, 11, 3)),
  name: "Ada Lovelace",
};

test("RFC 8032 test vector 1 signs as expected", async () => {
  const seed = "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60";
  const signer = await makeSigner(seed, "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
  assert.equal(signer.publicHex, "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
});

test("a secret that doesn't match the app's public key is refused", async () => {
  await assert.rejects(() => makeSigner(TEST_SECRET), /does not match/);
  await assert.rejects(() => makeSigner(TEST_SECRET, APP_PUBLIC_KEY_HEX), /does not match/);
  await assert.rejects(() => makeSigner("07", null), /32 bytes/);
});

test("the test secret's public key matches the C# tests", async () => {
  const signer = await makeSigner(TEST_SECRET, null);
  assert.equal(signer.publicHex, TEST_PUBLIC);
});

test("payload layout matches License.Payload", () => {
  const p = payload(42, new Date(Date.UTC(2026, 10, 17)), "Ada");
  assert.equal(toHex(p), "4d4b01012a000000" + "4001" + "03" + "416461");
});

test("names are cut to 60 bytes without breaking characters", () => {
  const bytes = fitName("é".repeat(40));
  assert.equal(new TextDecoder().decode(bytes), "é".repeat(30));
  assert.equal(new TextDecoder().decode(fitName("  Kim\u0007 ")), "Kim");
  assert.equal(new TextDecoder().decode(fitName("😀".repeat(20))), "😀".repeat(15));
});

test("keys look like MK1- groups of eight and match the shared vector", async () => {
  const signer = await makeSigner(TEST_SECRET, null);
  const key = await signer.key(SHARED_VECTOR.serial, SHARED_VECTOR.issued, SHARED_VECTOR.name);
  assert.match(key, /^MK1-([0-9A-HJKMNP-TV-Z]{8}-)*[0-9A-HJKMNP-TV-Z]{1,8}$/);
  console.log("shared vector key: " + key);
  assert.equal(key, (await import("./vector.js")).SHARED_KEY);
});

test("serials are the same for one checkout, differ between checkouts and stay above hand-sent keys", async () => {
  const a = await serialFor("cs_test_a1");
  assert.equal(a, await serialFor("cs_test_a1"));
  assert.notEqual(a, await serialFor("cs_test_a2"));
  for (let i = 0; i < 200; i++) {
    const s = await serialFor("cs_live_" + i);
    assert.ok(s >= FIRST_AUTOMATIC_SERIAL && s <= 0x7fffffff, String(s));
  }
});
