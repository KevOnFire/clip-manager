import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import standard from "./worker.js";

const createWorker = standard.create;
const TOKEN = "geheim-geheim_123";
const WEBHOOK = `https://discord.com/api/webhooks/42/${TOKEN}`;
const JPEG = new Uint8Array([0xff, 0xd8, 0xff, 0xe0, 1, 2, 3]);

function setup(...answers) {
  const sent = [];
  const waits = [];
  let time = 1_000_000;
  const worker = createWorker({
    send: async (url, init) => {
      sent.push({ url, init });
      const next = answers.length > 1 ? answers.shift() : answers[0];
      if (next instanceof Error) throw next;
      return next ? next() : Response.json({ id: "1" });
    },
    now: () => time,
    wait: async (ms) => waits.push(ms),
  });
  return { sent, waits, later: (ms) => (time += ms), post: (form, options) => worker.fetch(request(form, options), { WEBHOOK, ...options?.env }), worker };
}

function form(fields = {}, images = []) {
  const body = new FormData();
  for (const [key, value] of Object.entries({ art: "wunsch", text: "Bitte Clips zusammenfügen", ...fields })) body.append(key, value);
  for (const image of images) body.append("bild", new Blob([image]), "x.jpg");
  return body;
}

function request(body, { ip = "1.1.1.1", headers = {}, length } = {}) {
  const all = { "x-clippy": "1", "cf-connecting-ip": ip, "content-length": String(length ?? 1000), ...headers };
  return new Request("https://feedback.example/", { method: "POST", body, headers: all });
}

async function payload(sent) {
  return JSON.parse(sent.init.body.get("payload_json"));
}

async function expectError(response, status, code) {
  assert.equal(response.status, status);
  assert.deepEqual(await response.json(), { ok: false, fehler: code });
}

test("schickt Wunsch mit Name und PC-Infos an den Webhook", async () => {
  const { sent, post } = setup();
  const response = await post(form({ name: " pixel\npaul ", pc: "Clippy 0.290.0 · Windows 11" }));
  assert.equal(response.status, 200);
  assert.deepEqual(await response.json(), { ok: true });
  assert.equal(sent[0].url, WEBHOOK + "?wait=true");
  const body = await payload(sent[0]);
  assert.deepEqual(body.allowed_mentions, { parse: [] });
  assert.equal(body.embeds[0].title, "Wunsch");
  assert.equal(body.embeds[0].description, "Bitte Clips zusammenfügen");
  assert.equal(body.embeds[0].footer.text, "pixel paul · Clippy 0.290.0 · Windows 11");
});

test("hängt Bilder und Log mit eigenen Dateinamen an", async () => {
  const { sent, post } = setup();
  await post(form({ art: "fehler", log: "Zeile 1" }, [JPEG, JPEG]));
  const body = sent[0].init.body;
  assert.equal(body.get("files[0]").name, "bild-1.jpg");
  assert.equal(body.get("files[1]").name, "bild-2.jpg");
  assert.equal(body.get("files[2]").name, "fehler-log.txt");
  assert.equal(await body.get("files[2]").text(), "Zeile 1");
  assert.deepEqual(new Uint8Array(await body.get("files[0]").arrayBuffer()), JPEG);
  assert.equal((await payload(sent[0])).embeds[0].footer.text, "ohne Namen");
});

// Grenzen direkt aus dem Quelltext von Clippy, damit beide Seiten nicht auseinanderlaufen
function clippyLimit(file, name) {
  const source = readFileSync(new URL(`../src/ClipManager.Core/Feedback/${file}.cs`, import.meta.url), "utf8");
  const match = source.match(new RegExp(`const int ${name} = ([\\d_]+);`));
  assert.ok(match, `${name} fehlt in ${file}.cs`);
  return Number(match[1].replaceAll("_", ""));
}

function jpeg(size) {
  const bytes = new Uint8Array(size);
  bytes.set(JPEG);
  return bytes;
}

test("nimmt alles an, was Clippy höchstens schickt", async () => {
  const text = "ü".repeat(clippyLimit("FeedbackSender", "MaxTextLength") - 2) + "🐺";
  const name = "n".repeat(clippyLimit("FeedbackSender", "MaxNameLength"));
  const images = Array(clippyLimit("FeedbackSender", "MaxImages")).fill(jpeg(clippyLimit("FeedbackSender", "MaxImageBytes")));
  const log = "ü".repeat(clippyLimit("FeedbackLog", "MaxLength"));
  const { sent, post } = setup();
  assert.equal((await post(form({ art: "fehler", text, name, log }, images), { length: 6 * 1024 * 1024 })).status, 200);
  const { description, footer } = (await payload(sent[0])).embeds[0];
  assert.equal(description, text);
  assert.equal(footer.text, name);
  assert.equal(await sent[0].init.body.get(`files[${images.length}]`).text(), log);
});

test("versteht das Formular genau so, wie .NET es schreibt", async () => {
  const part = (name, value) => `--clippy-1\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Disposition: form-data; name="${name}"\r\n\r\n${value}\r\n`;
  const body = Buffer.concat([
    Buffer.from(part("art", "lob") + part("text", "Größe\n🐺 toll") + part("name", "jörg")),
    Buffer.from('--clippy-1\r\nContent-Type: image/jpeg\r\nContent-Disposition: form-data; name="bild"; filename="bild.jpg"\r\n\r\n'),
    JPEG,
    Buffer.from("\r\n--clippy-1--\r\n"),
  ]);
  const { sent, post } = setup();
  const response = await post(body, { length: body.length, headers: { "content-type": "multipart/form-data; boundary=clippy-1" } });
  assert.equal(response.status, 200);
  const { title, description, footer } = (await payload(sent[0])).embeds[0];
  assert.deepEqual([title, description, footer.text], ["Lob", "Größe\n🐺 toll", "jörg"]);
  assert.deepEqual(new Uint8Array(await sent[0].init.body.get("files[0]").arrayBuffer()), JPEG);
});

test("lehnt zu große Bilder ab und kürzt Name und PC-Infos", async () => {
  const big = setup();
  await expectError(await big.post(form({}, [jpeg(2 * 1024 * 1024 + 1)])), 413, "zu-gross");
  assert.equal(big.sent.length, 0);

  const { sent, post } = setup();
  await post(form({ name: "🐺".repeat(41), pc: "p".repeat(201) }));
  assert.equal((await payload(sent[0])).embeds[0].footer.text, "🐺".repeat(40) + " · " + "p".repeat(200));
});

test("versteckte Links werden entschärft", async () => {
  const { sent, post } = setup();
  await post(form({ text: "[klick](https://boese.example)" }));
  assert.equal((await payload(sent[0])).embeds[0].description, "\\[klick\\](https://boese.example)");
});

test("auch ein Backslash davor hilft nicht", async () => {
  const { sent, post } = setup();
  await post(form({ text: "\\[klick\\](https://boese.example)" }));
  assert.equal((await payload(sent[0])).embeds[0].description, "\\\\\\[klick\\\\\\](https://boese.example)");
});

test("ein IPv6-Anschluss zählt als eine Person", async () => {
  const { sent, post } = setup();
  for (let i = 1; i <= 7; i++) await post(form(), { ip: `2001:db8:1:2:${i}::${i}` });
  assert.equal(sent.length, 5);
  for (let i = 1; i <= 7; i++) await post(form(), { ip: `2001:db8::${i}` });
  assert.equal(sent.length, 10);
});

test("kaputte Anfragen sperren andere nicht aus", async () => {
  const { sent, post } = setup();
  for (let i = 0; i < 30; i++) await post(form({ text: "" }), { ip: `10.0.0.${i}` });
  assert.equal((await post(form(), { ip: "10.0.1.1" })).status, 200);
  assert.equal(sent.length, 1);
});

test("lehnt Unsinn ab, ohne Discord zu fragen", async () => {
  const cases = [
    [form({ art: "constructor" }), 400, "art"],
    [form({ text: "  " }), 400, "leer"],
    [form({ text: "x".repeat(1501) }), 400, "zu-lang"],
    [form({}, [JPEG, JPEG, JPEG, JPEG]), 400, "zu-viele-bilder"],
    [form({}, [new TextEncoder().encode("MZ exe")]), 400, "kein-bild"],
    [form({ bild: "text" }), 400, "kein-bild"],
    [form({ log: "x".repeat(128 * 1024 + 1) }), 413, "zu-gross"],
  ];
  for (const [body, status, code] of cases) {
    const { sent, post } = setup();
    await expectError(await post(body), status, code);
    assert.equal(sent.length, 0);
  }
});

test("prüft Kopf, Größe und Methode", async () => {
  const { sent, post, worker } = setup();
  await expectError(await post(form(), { headers: { "x-clippy": "" } }), 403, "nicht-clippy");
  await expectError(await post(form(), { length: 7 * 1024 * 1024 }), 413, "zu-gross");
  await expectError(await post(form(), { length: "abc" }), 411, "groesse-fehlt");
  await expectError(await post("kein Formular"), 400, "kaputt");
  await expectError(await worker.fetch(new Request("https://f.example/", { method: "PUT", body: "x" }), { WEBHOOK }), 405, "methode");
  assert.equal(sent.length, 0);
});

test("ohne oder mit falschem Secret geht nichts raus", async () => {
  for (const value of [undefined, "", "https://boese.example/api/webhooks/1/x", WEBHOOK + "@boese.example/"]) {
    const { sent, post, worker } = setup();
    await expectError(await post(form(), { env: { WEBHOOK: value } }), 503, "nicht-eingerichtet");
    assert.equal(sent.length, 0);
    const page = await (await worker.fetch(new Request("https://f.example/"), { WEBHOOK: value })).text();
    assert.doesNotMatch(page, /ist eingerichtet/);
  }
});

test("die Seite im Browser verrät den Link nicht", async () => {
  const page = await standard.fetch(new Request("https://f.example/"), { WEBHOOK: ` ${WEBHOOK}\n` });
  const text = await page.text();
  assert.match(text, /ist eingerichtet/);
  assert.ok(!text.includes(TOKEN));
});

test("bremst pro Person und lässt später wieder durch", async () => {
  const { sent, post, later } = setup();
  for (let i = 0; i < 5; i++) assert.equal((await post(form())).status, 200);
  await expectError(await post(form()), 429, "zu-viele");
  assert.equal((await post(form(), { ip: "2.2.2.2" })).status, 200);
  later(10 * 60_000 + 1);
  assert.equal((await post(form())).status, 200);
  assert.equal(sent.length, 7);
});

test("bremst alle zusammen", async () => {
  const { sent, post } = setup();
  for (let i = 0; i < 25; i++) await post(form(), { ip: `10.0.0.${i}` });
  assert.equal(sent.length, 20);
});

test("wartet kurz, wenn Discord bremst, und gibt sonst auf", async () => {
  const slow = (seconds) => () => Response.json({ retry_after: seconds }, { status: 429 });
  const once = setup(slow(1), () => new Response(null, { status: 204 }));
  assert.equal((await once.post(form({}, [JPEG]))).status, 200);
  assert.deepEqual(once.waits, [1200]);
  assert.equal(once.sent[1].init.body.get("files[0]").size, JPEG.length);

  const long = setup(slow(600));
  await expectError(await long.post(form()), 429, "zu-viele");
  assert.equal(long.sent.length, 1);

  const always = setup(slow(1));
  await expectError(await always.post(form()), 429, "zu-viele");
  assert.equal(always.sent.length, 3);
});

test("Fehler von Discord verraten den Link nicht", async () => {
  const cases = [
    [new Error("fetch failed " + WEBHOOK), 502, "discord"],
    [() => new Response(WEBHOOK, { status: 500 }), 502, "discord"],
    [() => new Response(WEBHOOK, { status: 404 }), 503, "nicht-eingerichtet"],
  ];
  const { log, error } = console;
  const logged = [];
  console.log = console.error = (...args) => logged.push(args.join(" "));
  try {
    for (const [reply, status, code] of cases) {
      const { sent, post } = setup(reply);
      await expectError(await post(form()), status, code);
      assert.equal(sent.length, 1);
    }
  } finally {
    Object.assign(console, { log, error });
  }

  assert.deepEqual(logged, []);
});
