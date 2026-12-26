# Feedback-Zwischenstelle

Clippy schickt Feedback nicht direkt an Discord, sondern an dieses kleine Programm bei Cloudflare. Erst dort kommt der
geheime Webhook-Link dazu. Er steht also weder in der exe noch hier im Repo.

## Einrichten (einmal, etwa 5 Minuten, kostenlos)

**Den Webhook-Link nie in einen Chat, ein Issue oder diese Dateien schreiben.** Er kommt nur in Schritt 4 bei Cloudflare rein.

1. Auf <https://dash.cloudflare.com/sign-up> ein kostenloses Konto anlegen und die E-Mail bestätigen.
2. Links auf **Workers & Pages** (manchmal unter „Compute“), dann einen neuen Worker mit der Vorlage **Hello World** anlegen.
   Name: `clippy-feedback`, dann **Deploy**.
3. **Edit code** öffnen, alles löschen, den ganzen Inhalt von [`worker.js`](worker.js) einfügen und oben rechts auf **Deploy**.
4. Zurück beim Worker: **Settings** → **Variables and Secrets** → **Add**. Typ **Secret**, Name `WEBHOOK`,
   bei Value den Webhook-Link aus Discord einfügen, dann **Deploy**.
   (In Discord: Channel-Einstellungen → Integrationen → Webhooks → Neuer Webhook → Webhook-URL kopieren.)
5. Die Adresse des Workers (`https://clippy-feedback.….workers.dev`) im Browser öffnen. Da muss stehen:
   „Clippy-Feedback ist eingerichtet.“

Diese Adresse ist nicht geheim. Sie steht in Clippy unter `FeedbackSender.Endpoint`
(`src/ClipManager.Core/Feedback/FeedbackSender.cs`).

## Was es kann und was nicht

- Niemand sieht den Link, auch nicht über die Adresse, Fehlermeldungen oder das Cloudflare-Dashboard.
- Es nimmt nur Wunsch/Fehler/Lob mit Text, bis zu 3 JPEG-Bildern und Log an und baut die Discord-Nachricht selbst.
- Wer die Adresse kennt, kann trotzdem Quatsch schicken. Dagegen gibt es eine Bremse (5 Nachrichten in 10 Minuten pro
  Anschluss, 20 pro Minute für alle). Sie zählt nur im Speicher und ist deshalb ein grober Schutz. Wird es zu viel: Webhook in Discord löschen
  oder das Secret entfernen, dann ist sofort Ruhe.

## Testen

`node --test` in diesem Ordner (läuft auch bei jedem Build). Nach einer Änderung an `worker.js` Schritt 3 wiederholen,
das passiert nicht von selbst.
