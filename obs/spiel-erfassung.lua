-- Spiel-Erfassung: zeigt, welches Programm die Spielaufnahme-Quelle gerade erfasst
-- (Modus "Beliebige Vollbildanwendung erfassen"). Mit "Audio erfassen (Beta)" kommt der Ton
-- genau von diesem Programm, also auch das, was auf Spur 2 (Spiel) landet.
--
-- Einbinden: OBS -> Werkzeuge -> Skripte -> "+" -> diese Datei auswählen.
-- Anzeige:
--   * im Skript-Fenster rechts (Knopf "Aktualisieren"),
--   * auf Wunsch in einer Text-Quelle (wird laufend aktualisiert),
--   * im Skript-Protokoll (jeder Wechsel mit Uhrzeit),
--   * Warnton, wenn ein Programm aus der Warnliste erfasst wird (z.B. Clippy),
--   * in Clippy oben (grüner Punkt + Programm / grauer Punkt "Nimmt kein Game-Audio auf").
--     Dafür schreibt das Skript den Stand nach %AppData%\ClipManager\obs-spiel.txt.
--   * Clips nach Spiel benennen: Ein gespeicherter Replay-Clip wird von „Replay 2026-12-11 20-15-03“
--     in „Valorant 2026-12-11 20-15-03“ umbenannt, wenn gerade ein Spiel erfasst wird (oder vor
--     Kurzem noch, innerhalb der Replaypuffer-Länge). Ohne Spiel bleibt der Name wie er ist.
--     Datum und Uhrzeit bleiben drin: Clippy liest daraus, wann der Clip gespeichert wurde.

local obs = obslua
local ffi = require("ffi")

ffi.cdef [[ int PlaySoundW(const void* sound, void* module, unsigned int flags);
            int MultiByteToWideChar(unsigned int cp, unsigned long flags, const char* str, int len, wchar_t* out, int outLen);
            int MoveFileExW(const wchar_t* from, const wchar_t* to, unsigned long flags);
            unsigned long GetFileAttributesW(const wchar_t* name); ]]
local winmm = ffi.load("winmm")
local SND_ASYNC, SND_NODEFAULT, SND_FILENAME = 0x0001, 0x0002, 0x00020000
local WARN_SOUND = "C:\\Windows\\Media\\Windows Exclamation.wav"

-- Einstellungen
local text_source_name = ""
local warn_list = "ClipManager.exe"
local warn_sound = true
local rename_clips = true

-- Zustand
local last_key = nil          -- letzter Stand (um Wechsel zu erkennen)
local status_text = "Noch nichts geprüft."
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

local function write_status(state, exe, title)
    if status_file == nil then return end
    local content = "state=" .. state .. "\nexe=" .. clean(exe) .. "\ntitle=" .. clean(title) .. "\n"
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
                local entry = { name = obs.obs_source_get_name(src), hooked = false, title = "", exe = "", audio = false }
                local st = obs.obs_source_get_settings(src)
                entry.audio = obs.obs_data_get_bool(st, "capture_audio")
                obs.obs_data_release(st)
                local ph = obs.obs_source_get_proc_handler(src)
                local cd = obs.calldata_create()
                if obs.proc_handler_call(ph, "get_hooked", cd) then
                    entry.hooked = obs.calldata_bool(cd, "hooked")
                    entry.title = obs.calldata_string(cd, "title") or ""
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
    if is_warned(e.exe) then s = "⚠ " .. s .. "  ← FALSCHES PROGRAMM" end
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
        lines = { "Keine Spielaufnahme-Quelle gefunden." }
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
    set_text_source("Spiel-Ton: " .. status_text)
    if audio_from ~= nil then
        write_status("capturing", audio_from.exe, audio_from.title)
    else
        write_status("idle", "", "")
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
    if not rename_clips then return end
    check()
    if last_game == nil or os.time() - last_game.time > buffer_seconds() then return end
    local path = last_replay_path()
    if path == nil or path == "" then return end
    table.insert(pending, { path = path, game = game_name(last_game.exe, last_game.title), tries = 0 })
    process_pending()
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
    return "<b>Spiel-Erfassung</b><br>Zeigt, welches Programm die Spielaufnahme " ..
           "(\"Beliebige Vollbildanwendung erfassen\" + \"Audio erfassen\") gerade erfasst – " ..
           "Bild und Ton kommen von diesem Programm.<br>" ..
           "Warnt mit einem Ton, wenn ein Programm aus der Warnliste erfasst wird.<br>" ..
           "Benennt gespeicherte Clips nach dem Spiel (\"Valorant 2026-12-11 20-15-03\")."
end

local status_prop = nil
local history_prop = nil

local function refresh_props()
    check()
    if status_prop ~= nil then
        obs.obs_property_set_description(status_prop, "Gerade erfasst:\n" .. status_text)
    end
    if history_prop ~= nil then
        local h = #history > 0 and table.concat(history, "\n") or "–"
        obs.obs_property_set_description(history_prop, "Letzte Wechsel:\n" .. h)
    end
end

function script_properties()
    local props = obs.obs_properties_create()

    status_prop = obs.obs_properties_add_text(props, "status", "Gerade erfasst: …", obs.OBS_TEXT_INFO)
    obs.obs_properties_add_button(props, "refresh", "Aktualisieren", function()
        refresh_props()
        return true
    end)
    history_prop = obs.obs_properties_add_text(props, "history", "Letzte Wechsel: –", obs.OBS_TEXT_INFO)

    local list = obs.obs_properties_add_list(props, "text_source", "Anzeige in Text-Quelle",
        obs.OBS_COMBO_TYPE_LIST, obs.OBS_COMBO_FORMAT_STRING)
    obs.obs_property_list_add_string(list, "(keine)", "")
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
        "Warnliste (Programme, mit Komma getrennt)", obs.OBS_TEXT_DEFAULT)
    obs.obs_properties_add_bool(props, "warn_sound", "Warnton abspielen")
    obs.obs_properties_add_bool(props, "rename_clips",
        "Clips nach Spiel benennen (z.B. \"Valorant 2026-12-11 20-15-03\")")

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
    obs.timer_add(check, 1000)
    obs.obs_frontend_add_event_callback(on_event)
end

function script_unload()
    obs.timer_remove(check)
    if rename_timer_on then obs.timer_remove(process_pending) end
    -- OBS geht zu: Clippy zeigt dann "OBS ist zu"
    last_written = nil
    write_status("closed", "", "")
end

-- Für Tests (OBS beachtet den Rückgabewert nicht)
return { game_name = game_name, clip_name = clip_name, name_from_title = name_from_title, name_from_exe = name_from_exe }
