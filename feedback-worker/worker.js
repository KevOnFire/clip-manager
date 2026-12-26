// Zwischenstelle fürs Feedback aus Clippy (Cloudflare Worker).
// Clippy schickt hierhin, und erst hier kommt der geheime Webhook-Link dazu. Er steht nur bei Cloudflare als
// Secret „WEBHOOK“: nie in diese Datei, ins Repo, in Antworten oder in Logs schreiben.
// Einrichten: siehe README.md daneben. Die Datei hat absichtlich keine Abhängigkeiten, damit man sie im Dashboard
// einfach einfügen kann.

const KINDS = {
  wunsch: { title: "Wunsch", color: 0xf0b27e },
  fehler: { title: "Fehler", color: 0xff8f8f },
  lob: { title: "Lob", color: 0x8fd6b4 },
};

const MAX_BODY = 6 * 1024 * 1024;
const MAX_TEXT = 1500;
const MAX_NAME = 40;
const MAX_INFO = 200;
const MAX_IMAGES = 3;
const MAX_IMAGE = 2 * 1024 * 1024;
const MAX_LOG = 128 * 1024;

// Bremse gegen Spam. Gilt pro laufendem Worker (Cloudflare startet je nach Ort mehrere), dazu bremst Discord selbst.
const PER_PERSON = { count: 5, ms: 10 * 60_000 };
const ALL = { count: 20, ms: 60_000 };
const MAX_WAIT_SECONDS = 5;

const WEBHOOK_PATTERN = /^https:\/\/(?:(?:canary|ptb)\.)?discord(?:app)?\.com\/api\/(?:v\d+\/)?webhooks\/\d+\/[\w-]+$/;

function createWorker({ send = (...args) => fetch(...args), now = Date.now, wait = sleep } = {}) {
  const seen = new Map();

  function allowed(key, limit) {
    const since = now() - limit.ms;
    const times = (seen.get(key) ?? []).filter((t) => t > since);
    const ok = times.length < limit.count;
    if (ok) times.push(now());
    seen.set(key, times);
    return ok;
  }

  function forgetOld() {
    if (seen.size < 1000) return;
    const since = now() - PER_PERSON.ms;
    for (const [key, times] of seen) {
      if (!times.some((t) => t > since)) seen.delete(key);
    }
  }

  async function handle(request, env) {
    const webhook = String(env?.WEBHOOK ?? "").trim();
    const ready = WEBHOOK_PATTERN.test(webhook);

    // Zum Nachschauen im Browser. Verrät nur, ob ein Link eingetragen ist.
    if (request.method === "GET") {
      const text = ready
        ? "Clippy-Feedback ist eingerichtet."
        : webhook
          ? "Clippy-Feedback läuft, aber der eingetragene Link ist kein Discord-Webhook."
          : "Clippy-Feedback läuft, aber das Secret WEBHOOK fehlt noch.";
      return new Response(text, { headers: { "content-type": "text/plain; charset=utf-8", "cache-control": "no-store" } });
    }

    if (request.method !== "POST") return answer(405, "methode");

    // Eigener Kopf: Fremde Internetseiten können ihn nicht heimlich über den Browser ihrer Besucher mitschicken.
    if (request.headers.get("x-clippy") !== "1") return answer(403, "nicht-clippy");
    if (!ready) return answer(503, "nicht-eingerichtet");

    const length = Number(request.headers.get("content-length"));
    if (!Number.isInteger(length) || length <= 0) return answer(411, "groesse-fehlt");
    if (length > MAX_BODY) return answer(413, "zu-gross");

    forgetOld();
    if (!allowed("person:" + connection(request), PER_PERSON)) return answer(429, "zu-viele");

    let form;
    try {
      form = await request.formData();
    } catch {
      return answer(400, "kaputt");
    }

    const message = await readMessage(form);
    if (typeof message === "string") return answer(message === "zu-gross" ? 413 : 400, message);

    // Erst hier zählen: Sonst könnte einer mit kaputten Anfragen alle anderen aussperren
    if (!allowed("alle", ALL)) return answer(429, "zu-viele");
    return deliver(webhook, message);
  }

  async function deliver(webhook, message) {
    for (let attempt = 0; ; attempt++) {
      let response;
      try {
        response = await send(webhook + "?wait=true", {
          method: "POST",
          headers: { "user-agent": "DiscordBot (https://github.com/KevOnFire/clip-manager, 1.0)" },
          body: toDiscord(message),
          redirect: "manual",
        });
      } catch {
        // Den Fehler nicht ausgeben: Darin könnte der Link stehen.
        return answer(502, "discord");
      }

      if (response.ok) return answer(200);
      if (response.status === 429) {
        // Cloudflare-Adressen teilen sich viele, deshalb bremst Discord hier schneller als sonst.
        const seconds = await retryAfter(response);
        if (attempt < 2 && seconds <= MAX_WAIT_SECONDS) {
          await wait(seconds * 1000 + 200);
          continue;
        }

        return answer(429, "zu-viele");
      }

      // Webhook in Discord gelöscht oder Link falsch
      return [401, 403, 404].includes(response.status) ? answer(503, "nicht-eingerichtet") : answer(502, "discord");
    }
  }

  // create: nur für die Tests. Ein eigener Export daneben könnte Cloudflare stören.
  return { fetch: handle, create: createWorker };
}

/** Prüft alles selbst nach, denn schicken kann hier jeder etwas. Ergebnis ist die Nachricht oder ein Fehlerkürzel. */
async function readMessage(form) {
  const kind = field(form, "art");
  const text = field(form, "text");
  if (!Object.hasOwn(KINDS, kind)) return "art";
  if (!text) return "leer";
  if (text.length > MAX_TEXT) return "zu-lang";

  const images = form.getAll("bild");
  if (images.length > MAX_IMAGES) return "zu-viele-bilder";
  for (const image of images) {
    if (typeof image === "string") return "kein-bild";
    if (image.size > MAX_IMAGE) return "zu-gross";
    const start = new Uint8Array(await image.slice(0, 3).arrayBuffer());
    if (start[0] !== 0xff || start[1] !== 0xd8 || start[2] !== 0xff) return "kein-bild";
  }

  const log = field(form, "log");
  if (log.length > MAX_LOG) return "zu-gross";
  return { kind, text, name: oneLine(field(form, "name"), MAX_NAME), info: oneLine(field(form, "pc"), MAX_INFO), images, log };
}

function toDiscord({ kind, text, name, info, images, log }) {
  const { title, color } = KINDS[kind];
  const body = new FormData();
  body.append(
    "payload_json",
    JSON.stringify({
      username: "Clippy Feedback",
      // @everyone und andere Erwähnungen lösen nichts aus
      allowed_mentions: { parse: [] },
      embeds: [{ title, color, description: plain(text), footer: { text: [name || "ohne Namen", info].filter(Boolean).join(" · ") } }],
    }),
  );
  let index = 0;
  for (const image of images) {
    body.append(`files[${index}]`, new Blob([image], { type: "image/jpeg" }), `bild-${++index}.jpg`);
  }

  if (log) body.append(`files[${index}]`, new Blob([log], { type: "text/plain" }), "fehler-log.txt");
  return body;
}

/** Eckige Klammern (und den Backslash davor) entschärfen: Sonst könnte jemand einen Link hinter harmlosem Text verstecken. */
function plain(text) {
  return text.replace(/[\\[\]]/g, "\\$&");
}

function field(form, name) {
  const value = form.get(name);
  return typeof value === "string" ? value.trim() : "";
}

function oneLine(text, max) {
  return Array.from(text.replace(/[\s\p{Cc}]+/gu, " ").trim()).slice(0, max).join("");
}

/** Internet-Anschluss. Bei IPv6 zählt nur das Netz (die ersten vier Blöcke), denn jeder Anschluss hat davon Unmengen Adressen. */
function connection(request) {
  const ip = request.headers.get("cf-connecting-ip") ?? "unbekannt";
  if (!ip.includes(":")) return ip;
  const [start, end] = ip.split("::");
  const blocks = start ? start.split(":") : [];
  if (end !== undefined) {
    const rest = end ? end.split(":").length : 0;
    while (blocks.length + rest < 8) blocks.push("0");
  }

  return blocks.slice(0, 4).join(":");
}

async function retryAfter(response) {
  let seconds;
  try {
    seconds = (await response.json()).retry_after;
  } catch {
    seconds = undefined;
  }

  seconds = Number(seconds ?? response.headers.get("retry-after") ?? 2);
  return Number.isFinite(seconds) && seconds >= 0 ? seconds : 2;
}

function answer(status, error) {
  return Response.json(error ? { ok: false, fehler: error } : { ok: true }, { status, headers: { "cache-control": "no-store" } });
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

export default createWorker();
