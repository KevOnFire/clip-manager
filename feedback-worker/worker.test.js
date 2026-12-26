import assert from "node:assert/strict";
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

test("versteckte Links werden entschärft", async () => {
  const { sent, post } = setup();
  await post(form({ text: "[klick](https://boese.example)" }));
  assert.equal((await payload(sent[0])).embeds[0].description, "\\[klick\\](https://boese.example)");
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
