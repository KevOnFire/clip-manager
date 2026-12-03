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

local obs = obslua
local ffi = require("ffi")

ffi.cdef [[ int PlaySoundW(const void* sound, void* module, unsigned int flags);
            int MultiByteToWideChar(unsigned int cp, unsigned long flags, const char* str, int len, wchar_t* out, int outLen); ]]
local winmm = ffi.load("winmm")
local SND_ASYNC, SND_NODEFAULT, SND_FILENAME = 0x0001, 0x0002, 0x00020000
local WARN_SOUND = "C:\\Windows\\Media\\Windows Exclamation.wav"

-- Einstellungen
local text_source_name = ""
local warn_list = "ClipManager.exe"
local warn_sound = true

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

local function check()
    local caps = read_captures()
    local lines, key = {}, ""
    local warned = false
    local audio_from = nil
    for _, e in ipairs(caps) do
        if e.hooked and e.audio and audio_from == nil then audio_from = e end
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
    set_text_source("Spiel-Ton: " .. status_text)
    if audio_from ~= nil then
        write_status("capturing", audio_from.exe, audio_from.title)
    else
        write_status("idle", "", "")
    end
end

-- ---------------------------------------------------------------- OBS-Teil

function script_description()
    return "<b>Spiel-Erfassung</b><br>Zeigt, welches Programm die Spielaufnahme " ..
           "(\"Beliebige Vollbildanwendung erfassen\" + \"Audio erfassen\") gerade erfasst – " ..
           "Bild und Ton kommen von diesem Programm.<br>" ..
           "Warnt mit einem Ton, wenn ein Programm aus der Warnliste erfasst wird."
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

    refresh_props()
    return props
end

function script_defaults(settings)
    obs.obs_data_set_default_string(settings, "text_source", "")
    obs.obs_data_set_default_string(settings, "warn_list", "ClipManager.exe")
    obs.obs_data_set_default_bool(settings, "warn_sound", true)
end

function script_update(settings)
    text_source_name = obs.obs_data_get_string(settings, "text_source")
    warn_list = obs.obs_data_get_string(settings, "warn_list")
    warn_sound = obs.obs_data_get_bool(settings, "warn_sound")
    last_key = nil   -- nach Änderung neu bewerten
end

function script_load(settings)
    local appdata = os.getenv("APPDATA")
    if appdata ~= nil and appdata ~= "" then
        -- Ordner legt Clippy selbst an (Einstellungen); gibt's ihn nicht, wird einfach nichts geschrieben
        status_file = appdata .. "\\ClipManager\\obs-spiel.txt"
    end
    obs.timer_add(check, 1000)
end

function script_unload()
    obs.timer_remove(check)
    -- OBS geht zu: Clippy zeigt dann "OBS ist zu"
    last_written = nil
    write_status("closed", "", "")
end
