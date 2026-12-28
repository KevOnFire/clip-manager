-- SPDX-License-Identifier: GPL-2.0-or-later
-- Copyright 2026 Kev (KevOnFire). Läuft in OBS, steht deshalb unter der GPL wie OBS selbst.
--
-- Spiel-Erfassung: zeigt, welches Programm die Spielaufnahme-Quelle gerade erfasst
-- (Modus "Beliebige Vollbildanwendung erfassen"). Mit "Audio erfassen (Beta)" kommt der Ton
-- genau von diesem Programm, also auch das, was auf Spur 2 (Spiel) landet.
--
-- Einbinden: OBS -> Werkzeuge -> Skripte -> "+" -> diese Datei auswählen.
-- Anzeige:
--   * im Skript-Fenster rechts (Knopf tr("Aktualisieren", "Refresh")),
--   * auf Wunsch in einer Text-Quelle (wird laufend aktualisiert),
--   * im Skript-Protokoll (jeder Wechsel mit Uhrzeit),
--   * Warnton, wenn ein Programm aus der Warnliste erfasst wird (z.B. Clippy),
--   * in Clippy oben (grüner Punkt + Programm / grauer Punkt "Nimmt kein Game-Audio auf").
--     Dafür schreibt das Skript den Stand nach %AppData%\ClipManager\obs-spiel.txt.
--   * Clips nach Spiel benennen: Ein gespeicherter Replay-Clip wird von „Replay 2026-12-11 20-15-03“
--     in „Valorant 2026-12-11 20-15-03“ umbenannt, wenn gerade ein Spiel erfasst wird (oder vor
--     Kurzem noch, innerhalb der Replaypuffer-Länge). Ohne Spiel bleibt der Name wie er ist.
--     Datum und Uhrzeit bleiben drin: Clippy liest daraus, wann der Clip gespeichert wurde.
--   * Clip-Einblendung: sagt Clippys Mini-Programm im Tray (ClippyMini.exe) Bescheid, dass ein Clip
--     gespeichert wurde. Läuft es nicht, passiert nichts.
--   * Mikro-Warnung: hört nach, ob vom Mikro überhaupt noch etwas in der Aufnahme ankommt, und sagt dem
--     Mini-Programm Bescheid, wenn es still ist. Wann gewarnt wird (und ob), entscheidet das Mini-Programm.
--   * „Recording: Valorant“: sagt dem Mini-Programm Bescheid, wenn ein neu gestartetes Spiel aufgenommen wird.

local obs = obslua
local ffi = require("ffi")

ffi.cdef [[ int PlaySoundW(const void* sound, void* module, unsigned int flags);
            int MultiByteToWideChar(unsigned int cp, unsigned long flags, const char* str, int len, wchar_t* out, int outLen);
            int MoveFileExW(const wchar_t* from, const wchar_t* to, unsigned long flags);
            unsigned long GetFileAttributesW(const wchar_t* name);
            typedef struct { uintptr_t id; unsigned long bytes; const void* data; } CLIPPY_COPYDATA;
            void* FindWindowW(const wchar_t* class_name, const wchar_t* title);
            unsigned long GetWindowThreadProcessId(void* hwnd, unsigned long* pid);
            intptr_t SendMessageTimeoutW(void* hwnd, unsigned int msg, uintptr_t w, intptr_t l,
                                         unsigned int flags, unsigned int ms, uintptr_t* result);
            void* obs_get_source_by_name(const char* name);
            void obs_source_release(void* source);
            void obs_source_get_audio_mix(const void* source, void* mix); ]]
local winmm = ffi.load("winmm")
local user32 = ffi.load("user32")
local SND_ASYNC, SND_NODEFAULT, SND_FILENAME = 0x0001, 0x0002, 0x00020000
local WARN_SOUND = "C:\\Windows\\Media\\Windows Exclamation.wav"

-- Einstellungen
local text_source_name = ""
local warn_list = "ClipManager.exe"
local warn_sound = true
local rename_clips = true

-- Sprache wie in OBS: Deutsch, sonst Englisch
local function tr(german, english)
    local ok, locale = pcall(function() return obs.obs_get_locale() end)
    if ok and type(locale) == "string" and locale:sub(1, 2) ~= "de" then return english end
    return german
end

-- Zustand
local last_key = nil          -- letzter Stand (um Wechsel zu erkennen)
local status_text = tr("Noch nichts geprüft.", "Nothing checked yet.")
local history = {}            -- letzte Wechsel (neueste oben)

local function wide(str)
    local len = ffi.C.MultiByteToWideChar(65001, 0, str, -1, nil, 0)
    local buf = ffi.new("wchar_t[?]", len)
    ffi.C.MultiByteToWideChar(65001, 0, str, -1, buf, len)
    return buf
end

local function play_warning()
    pcall(function()
        winmm.PlaySoundW(wide(WARN_SOUND), nil, SND_ASYNC + SND_NODEFAULT + SND_FILENAME)
    end)
end

local function is_warned(exe)
    if exe == nil or exe == "" then return false end
    local e = exe:lower()
    for item in warn_list:gmatch("[^,;]+") do
        local w = item:gsub("^%s+", ""):gsub("%s+$", ""):lower()
        if w ~= "" and e == w then return true end
    end
    return false
end

-- ---------------------------------------------------------------- Spielname für Clips

-- Bekannte Spiele, deren Programmname/Fenstertitel nicht schön ist (klein geschrieben).
local KNOWN_GAMES = {
    ["valorant-win64-shipping.exe"] = "Valorant",
    ["cs2.exe"] = "Counter-Strike 2",
    ["csgo.exe"] = "CS GO",
    ["fortniteclient-win64-shipping.exe"] = "Fortnite",
    ["minecraft.windows.exe"] = "Minecraft",
    ["r5apex.exe"] = "Apex Legends",
    ["r5apex_dx12.exe"] = "Apex Legends",
    ["league of legends.exe"] = "League of Legends",
    ["overwatch.exe"] = "Overwatch",
    ["rocketleague.exe"] = "Rocket League",
    ["gta5.exe"] = "GTA V",
    ["gta5_enhanced.exe"] = "GTA V",
    ["rainbowsix.exe"] = "Rainbow Six Siege",
    ["rainbowsix_vulkan.exe"] = "Rainbow Six Siege",
    ["rainbowsix_dx12.exe"] = "Rainbow Six Siege",
    ["cod.exe"] = "Call of Duty",
    ["dota2.exe"] = "Dota 2",
    ["eldenring.exe"] = "Elden Ring",
    ["robloxplayerbeta.exe"] = "Roblox",
    ["destiny2.exe"] = "Destiny 2",
    ["tslgame.exe"] = "PUBG",
    ["marvel-win64-shipping.exe"] = "Marvel Rivals",
    ["project8.exe"] = "Deadlock",
    ["deadlock.exe"] = "Deadlock",
    ["repo.exe"] = "R.E.P.O",
    ["lethal company.exe"] = "Lethal Company",
    ["discovery.exe"] = "The Finals",
    ["escapefromtarkov.exe"] = "Escape from Tarkov",
    ["rustclient.exe"] = "Rust",
    ["helldivers2.exe"] = "Helldivers 2",
    ["cyberpunk2077.exe"] = "Cyberpunk 2077",
    ["rdr2.exe"] = "Red Dead Redemption 2",
    ["deadbydaylight-win64-shipping.exe"] = "Dead by Daylight",
    ["phasmophobia.exe"] = "Phasmophobia",
    ["warframe.x64.exe"] = "Warframe",
    ["pathofexile_x64.exe"] = "Path of Exile",
    ["pathofexile_x64steam.exe"] = "Path of Exile",
    ["fallguys_client_game.exe"] = "Fall Guys",
    ["rust.exe"] = "Rust",
    ["thefinals.exe"] = "The Finals",
}

-- Zeichen, die in Windows-Dateinamen nicht erlaubt sind, und Steuerzeichen raus; Leerzeichen zusammenfassen.
local function safe_file_part(text)
    local t = (text or "")
    t = t:gsub("\226\132\162", ""):gsub("\194\174", ""):gsub("\194\169", "")   -- ™ ® ©
    t = t:gsub('[%c\\/:%*%?"<>|]', " ")
    t = t:gsub("%s+", " "):gsub("^%s+", ""):gsub("[%s%.]+$", "")
    -- höchstens 40 Bytes, aber nie mitten in einem UTF-8-Zeichen abschneiden
    if #t > 40 then
        local cut = 40
        while cut > 0 and t:byte(cut + 1) ~= nil and t:byte(cut + 1) >= 0x80 and t:byte(cut + 1) < 0xC0 do
            cut = cut - 1
        end
        t = t:sub(1, cut):gsub("[%s%.]+$", "")
    end
    return t
end

-- Fenstertitel aufräumen: „Minecraft* 1.21.4 - Einzelspieler“ → „Minecraft“
local function name_from_title(title)
    local t = title or ""
    for _, sep in ipairs({ " - ", " \226\128\147 ", " \226\128\148 ", " | ", " : " }) do
        local i = t:find(sep, 1, true)
        if i ~= nil and i > 1 then t = t:sub(1, i - 1) end
    end
    t = t:gsub("%b()", " "):gsub("%b[]", " "):gsub("%*", " ")
    -- Versionsnummern (1.21.4, v2.0) und Technik-Zusätze weg
    local words = {}
    for w in t:gmatch("%S+") do
        local lw = w:lower()
        if not (w:match("^[vV]?%d+%.%d[%d%.]*$") or lw == "dx11" or lw == "dx12" or lw == "vulkan" or lw == "x64") then
            table.insert(words, w)
        end
    end
    return safe_file_part(table.concat(words, " "))
end

-- Programmname aufräumen: „Hollow_Knight-Win64-Shipping.exe“ → „Hollow Knight“
local function name_from_exe(exe)
    local e = (exe or ""):gsub("%.[eE][xX][eE]$", "")
    for _, suffix in ipairs({ "%-Win64%-Shipping$", "%-Shipping$", "%-Win64$", "_x64$", "%.x64$", "_dx12$", "_dx11$" }) do
        e = e:gsub(suffix, "")
    end
    e = e:gsub("_", " ")
    return safe_file_part(e)
end

-- Anzeigename des Spiels: bekannte Spiele, sonst Fenstertitel, sonst Programmname.
local function game_name(exe, title)
    local known = KNOWN_GAMES[(exe or ""):lower()]
    if known ~= nil then return known end
    local n = name_from_title(title)
    if n ~= "" then return n end
    return name_from_exe(exe)
end

-- Neuer Dateiname (ohne Ordner): Datum + Uhrzeit aus dem alten Namen bleiben, „Replay“ wird zum Spielnamen.
-- nil = nicht umbenennen.
local function clip_name(old_file, game)
    if game == nil or game == "" then return nil end
    local base, ext = old_file:match("^(.*)(%.[^%.]+)$")
    if base == nil then base, ext = old_file, "" end
    if base:sub(1, #game):lower() == game:lower() then return nil end   -- heißt schon so
    local stamp = base:match("%d%d%d%d%-%d%d%-%d%d[ _]%d%d%-%d%d%-%d%d")
    if stamp ~= nil then
        return game .. " " .. stamp .. ext
    end
    return game .. " " .. base .. ext
end

-- ---------------------------------------------------------------- Datei für Clippy

local status_file = nil
local last_written = nil
local last_write_time = 0

local function clean(v) return (v or ""):gsub("[\r\n]", " ") end

local mic_state = "idle"      -- idle (keine Aufnahme) / ok / silent (seit 10 s kein Ton) / none (kein Mikro in OBS) / unknown

local function write_status(state, exe, title)
    if status_file == nil then return end
    local content = "state=" .. state .. "\nexe=" .. clean(exe) .. "\ntitle=" .. clean(title) .. "\nsignal=1\nstart=1\nmic=" .. mic_state .. "\n"
    local now = os.time()
    -- nur bei Änderung schreiben, sonst alle 5 s als Lebenszeichen
    if content == last_written and now - last_write_time < 5 then return end
    local tmp = status_file .. ".tmp"
    local f = io.open(tmp, "wb")
    if f == nil then return end
    f:write(content .. "time=" .. tostring(now) .. "\n")
    f:close()
    os.remove(status_file)
    os.rename(tmp, status_file)
    last_written = content
    last_write_time = now
end

-- Alle Spielaufnahme-Quellen abfragen: { name, hooked, title, exe, audio }
local function read_captures()
    local result = {}
    local sources = obs.obs_enum_sources()
    if sources ~= nil then
        for _, src in ipairs(sources) do
            if obs.obs_source_get_unversioned_id(src) == "game_capture" then
                local entry = { name = obs.obs_source_get_name(src), hooked = false, title = "", class = "", exe = "", audio = false }
                local st = obs.obs_source_get_settings(src)
                entry.audio = obs.obs_data_get_bool(st, "capture_audio")
                obs.obs_data_release(st)
                local ph = obs.obs_source_get_proc_handler(src)
                local cd = obs.calldata_create()
                if obs.proc_handler_call(ph, "get_hooked", cd) then
                    entry.hooked = obs.calldata_bool(cd, "hooked")
                    entry.title = obs.calldata_string(cd, "title") or ""
                    entry.class = obs.calldata_string(cd, "class") or ""
                    entry.exe = obs.calldata_string(cd, "executable") or ""
                end
                obs.calldata_destroy(cd)
                table.insert(result, entry)
            end
        end
        obs.source_list_release(sources)
    end
    return result
end

local function describe(e)
    if not e.hooked then return e.name .. ": erfasst gerade nichts" end
    local s = e.name .. ": " .. (e.exe ~= "" and e.exe or "?")
    if e.title ~= "" then s = s .. "  (" .. e.title .. ")" end
    if not e.audio then s = s .. "  [Audio erfassen ist aus]" end
    if is_warned(e.exe) then s = "⚠ " .. s .. tr("  ← FALSCHES PROGRAMM", "  ← WRONG PROGRAM") end
    return s
end

local function set_text_source(text)
    if text_source_name == "" then return end
    local src = obs.obs_get_source_by_name(text_source_name)
    if src == nil then return end
    local settings = obs.obs_data_create()
    obs.obs_data_set_string(settings, "text", text)
    obs.obs_source_update(src, settings)
    obs.obs_data_release(settings)
    obs.obs_source_release(src)
end

local last_game = nil   -- zuletzt erfasstes Spiel { exe, title, time }
local check_start        -- „Recording: Spiel“, siehe unten

local function check()
    local caps = read_captures()
    local lines, key = {}, ""
    local warned = false
    local audio_from = nil
    local any_hooked = nil
    for _, e in ipairs(caps) do
        if e.hooked and e.audio and audio_from == nil then audio_from = e end
        if e.hooked and any_hooked == nil and not is_warned(e.exe) then any_hooked = e end
        table.insert(lines, describe(e))
        key = key .. e.name .. "|" .. tostring(e.hooked) .. "|" .. e.exe .. "|" .. e.title .. ";"
        if e.hooked and is_warned(e.exe) then warned = true end
    end
    if #caps == 0 then
        lines = { tr("Keine Spielaufnahme-Quelle gefunden.", "No game capture source found.") }
    end
    status_text = table.concat(lines, "\n")

    if key ~= last_key then
        last_key = key
        local stamp = os.date("%H:%M:%S")
        for _, l in ipairs(lines) do
            obs.script_log(obs.LOG_INFO, stamp .. "  " .. l)
        end
        table.insert(history, 1, stamp .. "  " .. table.concat(lines, " | "))
        while #history > 6 do table.remove(history) end
        if warned and warn_sound then play_warning() end
    end
    local game = audio_from ~= nil and not is_warned(audio_from.exe) and audio_from or any_hooked
    if game ~= nil then
        last_game = { exe = game.exe, title = game.title, time = os.time() }
    end
    check_start(game)
    set_text_source(tr("Spiel-Ton: ", "Game audio: ") .. status_text)
    if audio_from ~= nil then
        write_status("capturing", audio_from.exe, audio_from.title)
    else
        write_status("idle", "", "")
    end
end

-- ---------------------------------------------------------------- Clip-Einblendung

local MINI_CLASS = "ClippyMini"        -- Fensterklasse von ClippyMini.exe
local COPYDATA_ID = 0x434C4950         -- "CLIP"
local WM_COPYDATA, SMTO_ABORTIFHUNG = 0x004A, 0x0002

-- Text der Nachricht (UTF-8, eine Angabe pro Zeile; gelesen von ToastSignal.Parse)
local function signal_text(game, title, path)
    return "event=clip\ngame=" .. clean(game) .. "\ntitle=" .. clean(title) .. "\npath=" .. clean(path) .. "\n"
end

-- Mini-Programm Bescheid geben. Wartet höchstens 0,2 s, damit OBS nie hängt.
local function send_text(text)
    pcall(function()
        local window = user32.FindWindowW(wide(MINI_CLASS), nil)
        if window == nil then return end
        local data = ffi.new("CLIPPY_COPYDATA[1]")
        data[0].id = COPYDATA_ID
        data[0].bytes = #text
        data[0].data = ffi.cast("const void*", text)
        user32.SendMessageTimeoutW(window, WM_COPYDATA, 0, ffi.cast("intptr_t", data), SMTO_ABORTIFHUNG, 200, nil)
    end)
end

local function send_signal(game, title, path) send_text(signal_text(game, title, path)) end

-- ---------------------------------------------------------------- „Recording: Spiel“

local START_WAIT = 3         -- so viele Sekunden muss OBS am Spiel dranbleiben (Startbilder und Wechsel beim Laden)
local START_AGAIN = 600      -- Prozess nicht zu erkennen: nach so langer Pause gilt es als neu gestartet
local started = {}           -- schon gemeldet: exe -> { pid (0 = unbekannt), since, seen }
local start_exe, start_since, start_pid = nil, 0, 0

-- Prozessnummer des Spiels, 0 = Fenster nicht gefunden
local function process_of(game)
    local pid = 0
    pcall(function()
        local window = user32.FindWindowW(game.class ~= "" and wide(game.class) or nil, wide(game.title))
        if window == nil then return end
        local out = ffi.new("unsigned long[1]")
        user32.GetWindowThreadProcessId(window, out)
        pid = tonumber(out[0])
    end)
    return pid
end

local function is_recording()
    return obs.obs_frontend_replay_buffer_active() or obs.obs_frontend_recording_active() or obs.obs_frontend_streaming_active()
end

-- Einmal pro Spielstart melden, und nur, wenn wirklich aufgenommen wird. Beim Raus- und Reintabben lässt OBS das Spiel
-- oft kurz los: Solange es derselbe Prozess ist, kommt nichts nochmal. Beim Beenden kommt nie etwas.
check_start = function(game)
    if game == nil or game.exe == "" then
        start_exe = nil
        return
    end
    local now = obs.os_gettime_ns() / 1e9
    if start_exe ~= game.exe then
        start_exe, start_since, start_pid = game.exe, now, 0
    end
    local before = started[game.exe]
    if before ~= nil and start_since == before.since then
        before.seen = now
        return
    end
    -- Gleich nachsehen: OBS kennt nur den Fenstertitel vom Anfang, manche Spiele ändern ihn später
    if start_pid == 0 then start_pid = process_of(game) end
    if now - start_since < START_WAIT or not is_recording() then return end
    local pid = start_pid
    local same = before ~= nil and pid == before.pid
    if before ~= nil and (pid == 0 or before.pid == 0) then same = now - before.seen < START_AGAIN end
    started[game.exe] = { pid = pid ~= 0 and pid or same and before.pid or 0, since = start_since, seen = now }
    if same then return end
    send_text("event=start\ngame=" .. clean(game_name(game.exe, game.title)) .. "\ntitle=" .. clean(game.title) .. "\n")
end

-- ---------------------------------------------------------------- Mikro-Warnung

local MIC_KINDS = { wasapi_input_capture = true, asio_input_capture = true,
                    pulse_input_capture = true, alsa_input_capture = true, coreaudio_input_capture = true }
local MIC_FRAMES, MIC_CHANNELS, MIC_MIXES = 1024, 8, 6     -- feste Größen in OBS (AUDIO_OUTPUT_FRAMES usw.)
local MIC_NOISE = 4e-5       -- leiser ist nur noch digitale Null (etwa 1 Stufe bei 16 Bit); echte Mikros rauschen lauter
local MIC_REPORT = 10        -- ab so vielen Sekunden Stille Bescheid geben, dann im selben Abstand wieder

local libobs = nil
local mic_mix = nil          -- Zeiger auf den Ton, großzügig bemessen, falls OBS mal mehr Spuren bekommt
local mic_quiet = 0          -- Sekunden ohne Ton
local mic_reported = false   -- das Mini-Programm weiß, dass es still ist
local mic_was_recording = false
local mic_checked = nil      -- wann zuletzt geprüft (Sekunden)

-- Ist im Ton dieser Quelle gerade etwas drin? Gelesen wird genau das, was OBS auf die Spuren mischt:
-- nach Filtern, Lautstärkeregler und Stumm-Schalter. OBS erlaubt den Blick von hier aus, ohne dass etwas mithört.
-- Wichtig: OBS füllt nur Spuren, die gerade aufgenommen werden. Ohne Aufnahme ist deshalb alles still, und beim
-- Mikro müssen alle seine Spuren geprüft werden, nicht nur die erste.
local function source_has_sound(src)
    local mixers = obs.obs_source_get_audio_mixers(src)
    local source = libobs.obs_get_source_by_name(obs.obs_source_get_name(src))
    if source == nil then return false end
    ffi.fill(mic_mix, ffi.sizeof(mic_mix))
    libobs.obs_source_get_audio_mix(source, mic_mix)
    local found = false
    for track = 0, MIC_MIXES - 1 do
        if math.floor(mixers / 2 ^ track) % 2 == 1 then
            for ch = 0, MIC_CHANNELS - 1 do
                local data = mic_mix[track * MIC_CHANNELS + ch]
                if data ~= nil and not found then
                    for i = 0, MIC_FRAMES - 1 do
                        local v = data[i]
                        if v > MIC_NOISE or v < -MIC_NOISE then
                            found = true
                            break
                        end
                    end
                end
            end
        end
    end
    libobs.obs_source_release(source)
    return found
end

-- true = mindestens ein Mikro liefert Ton, false = alle still, nil = kein Mikro in OBS
local function hear_mic()
    local result = nil
    local sources = obs.obs_enum_sources()
    if sources == nil then return nil end
    local ok, problem = pcall(function()
        for _, src in ipairs(sources) do
            if result ~= true and MIC_KINDS[obs.obs_source_get_unversioned_id(src)] then
                -- nicht in der Szene, abgesteckt oder stumm: kommt nicht in die Aufnahme. Mit Sprechtaste ist Stille normal.
                result = obs.obs_source_active(src) and not obs.obs_source_muted(src) and not obs.obs_source_audio_pending(src)
                         and (obs.obs_source_push_to_talk_enabled(src) or source_has_sound(src))
            end
        end
    end)
    obs.source_list_release(sources)
    if not ok then error(problem) end
    return result
end

local function mic_signal(event)
    send_text("event=" .. event .. "\nseconds=" .. mic_quiet .. "\ntitle=" .. clean(last_game ~= nil and last_game.title or "") .. "\n")
end

local function mic_done(event)
    if mic_reported then mic_signal(event) end
    mic_reported = false
    mic_quiet = 0
end

-- Einmal pro Sekunde. Nach dem Energiesparen holt OBS verpasste Aufrufe im Schnelldurchlauf nach: die zählen nicht,
-- und nach so einer Lücke geht es bei null los, sonst wäre es gleich „seit Minuten still“.
local function check_mic()
    if mic_state == "unknown" then return end
    local now = obs.os_gettime_ns() / 1e9
    if mic_checked ~= nil and now - mic_checked < 0.5 then return end
    if mic_checked ~= nil and now - mic_checked > 5 then mic_quiet = 0 end
    mic_checked = now
    local recording = is_recording()
    if recording ~= mic_was_recording then
        -- neue Aufnahme fängt bei null an, nach dem Ende gibt es nichts mehr zu warnen
        mic_was_recording = recording
        mic_done("micoff")
    end
    if not recording then
        mic_state = "idle"
        return
    end
    local ok, heard = pcall(hear_mic)
    if not ok then
        -- OBS hat sich hier geändert: lieber gar nicht warnen als falsch
        obs.script_log(obs.LOG_WARNING, "Mikro-Warnung geht mit dieser OBS-Version nicht: " .. tostring(heard))
        mic_done("micoff")
        mic_state = "unknown"
    elseif heard == nil then
        mic_done("micoff")
        mic_state = "none"
    elseif heard then
        mic_done("micok")
        mic_state = "ok"
    else
        mic_quiet = mic_quiet + 1
        if mic_quiet % MIC_REPORT == 0 then
            mic_state = "silent"
            mic_reported = true
            mic_signal("mic")
        end
    end
end

-- ---------------------------------------------------------------- Clips umbenennen

local MOVEFILE_COPY_ALLOWED = 0x2
local INVALID_ATTRIBUTES = 0xFFFFFFFF
local pending = {}          -- { path, game, tries }
local rename_timer_on = false

local function exists(path)
    return ffi.C.GetFileAttributesW(wide(path)) ~= INVALID_ATTRIBUTES
end

-- Länge des Replaypuffers in Sekunden (so lange zählt ein gerade beendetes Spiel noch)
local function buffer_seconds()
    local seconds = 0
    pcall(function()
        local out = obs.obs_frontend_get_replay_buffer_output()
        if out ~= nil then
            local st = obs.obs_output_get_settings(out)
            seconds = obs.obs_data_get_int(st, "max_time_sec")
            obs.obs_data_release(st)
            obs.obs_output_release(out)
        end
    end)
    if seconds == nil or seconds <= 0 then seconds = 120 end
    return seconds
end

-- Pfad des gerade gespeicherten Clips
local function last_replay_path()
    local path = nil
    pcall(function() path = obs.obs_frontend_get_last_replay() end)
    if path ~= nil and path ~= "" then return path end
    pcall(function()
        local out = obs.obs_frontend_get_replay_buffer_output()
        if out ~= nil then
            local cd = obs.calldata_create()
            local ph = obs.obs_output_get_proc_handler(out)
            if obs.proc_handler_call(ph, "get_last_replay", cd) then
                path = obs.calldata_string(cd, "path")
            end
            obs.calldata_destroy(cd)
            obs.obs_output_release(out)
        end
    end)
    return path
end

-- Einmal versuchen. true = erledigt (umbenannt oder aufgegeben), false = später nochmal (Datei noch offen).
local function try_rename(job)
    local path = job.path:gsub("/", "\\")
    local dir, file = path:match("^(.*\\)([^\\]+)$")
    if dir == nil then return true end
    local new_file = clip_name(file, job.game)
    if new_file == nil then return true end
    if not exists(path) then return true end

    local base, ext = new_file:match("^(.*)(%.[^%.]+)$")
    if base == nil then base, ext = new_file, "" end
    local target = dir .. new_file
    local n = 2
    while exists(target) and n < 100 do
        target = dir .. base .. " (" .. n .. ")" .. ext
        n = n + 1
    end

    if ffi.C.MoveFileExW(wide(path), wide(target), MOVEFILE_COPY_ALLOWED) ~= 0 then
        obs.script_log(obs.LOG_INFO, "Clip umbenannt: " .. file .. "  ->  " .. target:match("[^\\]+$"))
        job.path = target
        return true
    end
    job.tries = job.tries + 1
    if job.tries >= 40 then
        obs.script_log(obs.LOG_WARNING, "Clip konnte nicht umbenannt werden (Datei noch offen?): " .. path)
        return true
    end
    return false
end

local function process_pending()
    local still = {}
    for _, job in ipairs(pending) do
        if not try_rename(job) then table.insert(still, job) end
    end
    pending = still
    if #pending == 0 and rename_timer_on then
        obs.timer_remove(process_pending)
        rename_timer_on = false
    end
end

local function on_replay_saved()
    check()
    local path = last_replay_path()
    if path == nil then path = "" end
    if last_game == nil or os.time() - last_game.time > buffer_seconds() then
        send_signal("", "", path)
        return
    end
    local game = game_name(last_game.exe, last_game.title)
    if not rename_clips or path == "" then
        send_signal(game, last_game.title, path)
        return
    end
    local job = { path = path, game = game, tries = 0 }
    table.insert(pending, job)
    process_pending()
    -- erst nach dem Umbenennen, damit das Vorschaubild den richtigen Namen hat und die Datei nicht blockiert
    send_signal(game, last_game.title, job.path)
    -- Datei noch gesperrt (z.B. Clippy liest gerade das Vorschaubild): alle 0,5 s nochmal, bis zu 20 s
    if #pending > 0 and not rename_timer_on then
        obs.timer_add(process_pending, 500)
        rename_timer_on = true
    end
end

local function on_event(event)
    if event == obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_SAVED then
        on_replay_saved()
    end
end

-- ---------------------------------------------------------------- OBS-Teil

function script_description()
    return tr("<b>Spiel-Erfassung</b><br>Zeigt, welches Programm die Spielaufnahme " ..
           "(\"Beliebige Vollbildanwendung erfassen\" + \"Audio erfassen\") gerade erfasst – " ..
           "Bild und Ton kommen von diesem Programm.<br>" ..
           "Warnt mit einem Ton, wenn ein Programm aus der Warnliste erfasst wird.<br>" ..
           "Benennt gespeicherte Clips nach dem Spiel (\"Valorant 2026-12-11 20-15-03\").",
           "<b>Game capture</b><br>Shows which program the game capture " ..
           "(\"Capture any fullscreen application\" + \"Capture audio\") is capturing right now – " ..
           "video and audio come from this program.<br>" ..
           "Warns with a sound if a program from the warning list is captured.<br>" ..
           "Names saved clips after the game (\"Valorant 2026-12-11 20-15-03\").")
end

local status_prop = nil
local history_prop = nil

local function refresh_props()
    check()
    if status_prop ~= nil then
        obs.obs_property_set_description(status_prop, tr("Gerade erfasst:", "Capturing now:") .. "\n" .. status_text)
    end
    if history_prop ~= nil then
        local h = #history > 0 and table.concat(history, "\n") or "–"
        obs.obs_property_set_description(history_prop, tr("Letzte Wechsel:", "Recent changes:") .. "\n" .. h)
    end
end

function script_properties()
    local props = obs.obs_properties_create()

    status_prop = obs.obs_properties_add_text(props, "status", tr("Gerade erfasst: …", "Capturing now: …"), obs.OBS_TEXT_INFO)
    obs.obs_properties_add_button(props, "refresh", tr("Aktualisieren", "Refresh"), function()
        refresh_props()
        return true
    end)
    history_prop = obs.obs_properties_add_text(props, "history", tr("Letzte Wechsel: –", "Recent changes: –"), obs.OBS_TEXT_INFO)

    local list = obs.obs_properties_add_list(props, "text_source", tr("Anzeige in Text-Quelle", "Show in text source"),
        obs.OBS_COMBO_TYPE_LIST, obs.OBS_COMBO_FORMAT_STRING)
    obs.obs_property_list_add_string(list, tr("(keine)", "(none)"), "")
    local sources = obs.obs_enum_sources()
    if sources ~= nil then
        for _, src in ipairs(sources) do
            local id = obs.obs_source_get_unversioned_id(src)
            if id == "text_gdiplus" or id == "text_ft2_source" then
                local n = obs.obs_source_get_name(src)
                obs.obs_property_list_add_string(list, n, n)
            end
        end
        obs.source_list_release(sources)
    end

    obs.obs_properties_add_text(props, "warn_list",
        tr("Warnliste (Programme, mit Komma getrennt)", "Warning list (programs, separated by commas)"), obs.OBS_TEXT_DEFAULT)
    obs.obs_properties_add_bool(props, "warn_sound", tr("Warnton abspielen", "Play warning sound"))
    obs.obs_properties_add_bool(props, "rename_clips",
        tr("Clips nach Spiel benennen (z.B. \"Valorant 2026-12-11 20-15-03\")",
            "Name clips after the game (e.g. \"Valorant 2026-12-11 20-15-03\")"))

    refresh_props()
    return props
end

function script_defaults(settings)
    obs.obs_data_set_default_string(settings, "text_source", "")
    obs.obs_data_set_default_string(settings, "warn_list", "ClipManager.exe")
    obs.obs_data_set_default_bool(settings, "warn_sound", true)
    obs.obs_data_set_default_bool(settings, "rename_clips", true)
end

function script_update(settings)
    text_source_name = obs.obs_data_get_string(settings, "text_source")
    warn_list = obs.obs_data_get_string(settings, "warn_list")
    warn_sound = obs.obs_data_get_bool(settings, "warn_sound")
    rename_clips = obs.obs_data_get_bool(settings, "rename_clips")
    last_key = nil   -- nach Änderung neu bewerten
end

function script_load(settings)
    local appdata = os.getenv("APPDATA")
    if appdata ~= nil and appdata ~= "" then
        -- Ordner legt Clippy selbst an (Einstellungen); gibt's ihn nicht, wird einfach nichts geschrieben
        status_file = appdata .. "\\ClipManager\\obs-spiel.txt"
    end
    local ok = pcall(function()
        libobs = ffi.load("obs")               -- schon geladen, das ist OBS selbst
        mic_mix = ffi.new("const float*[256]")
    end)
    if not ok then mic_state = "unknown" end
    obs.timer_add(check, 1000)
    obs.timer_add(check_mic, 1000)
    obs.obs_frontend_add_event_callback(on_event)
end

function script_unload()
    obs.timer_remove(check)
    obs.timer_remove(check_mic)
    mic_done("micoff")
    if rename_timer_on then obs.timer_remove(process_pending) end
    -- OBS geht zu: Clippy zeigt dann "OBS ist zu"
    last_written = nil
    write_status("closed", "", "")
end

-- Für Tests (OBS beachtet den Rückgabewert nicht)
return { game_name = game_name, clip_name = clip_name, name_from_title = name_from_title, name_from_exe = name_from_exe,
         signal_text = signal_text, on_replay_saved = on_replay_saved }
