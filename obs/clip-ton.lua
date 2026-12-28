-- SPDX-License-Identifier: GPL-2.0-or-later
-- Copyright 2026 Kev (KevOnFire). Läuft in OBS, steht deshalb unter der GPL wie OBS selbst.
--
-- Clip-Ton: spielt einen Ton ab, sobald OBS einen Replay-Clip gespeichert hat.
-- Außerdem startet es auf Wunsch den Replaypuffer automatisch, sobald OBS fertig geladen ist.
-- Einbinden: OBS -> Werkzeuge -> Skripte -> "+" -> diese Datei auswählen
-- (macht Clippys OBS-Einrichtung automatisch).
-- Rechts im Skript-Fenster kann man eine eigene .wav-Datei und die Lautstärke einstellen.

local obs = obslua
local ffi = require("ffi")

ffi.cdef [[ int PlaySoundW(const void* sound, void* module, unsigned int flags);
            int MultiByteToWideChar(unsigned int cp, unsigned long flags, const char* str, int len, wchar_t* out, int outLen); ]]
local winmm = ffi.load("winmm")

local SND_ASYNC = 0x0001
local SND_NODEFAULT = 0x0002
local SND_MEMORY = 0x0004
local SND_FILENAME = 0x00020000
local WINDOWS_SOUND = "C:\\Windows\\Media\\Windows Notify System Generic.wav"

-- Standard-Ton: Clippy-Ton aus dem Ordner "toene" neben dem Skript, sonst ein Windows-Ton.
local function default_sound()
    local ok, dir = pcall(script_path)
    if ok and dir ~= nil and dir ~= "" then
        local path = dir .. "toene/0 Clippy.wav"
        local f = io.open(path, "rb")
        if f then
            f:close()
            return path
        end
    end
    return WINDOWS_SOUND
end

local DEFAULT_SOUND = WINDOWS_SOUND

local sound_path = DEFAULT_SOUND
local volume = 100        -- Prozent (0..100)
local auto_replay = true  -- Replaypuffer beim Start von OBS automatisch starten
local playing = nil       -- Puffer des laufenden Tons (muss leben, solange er spielt)

-- Pfad nach UTF-16 umwandeln (damit Umlaute im Pfad klappen)
local function wide(str)
    local len = ffi.C.MultiByteToWideChar(65001, 0, str, -1, nil, 0)
    local buf = ffi.new("wchar_t[?]", len)
    ffi.C.MultiByteToWideChar(65001, 0, str, -1, buf, len)
    return buf
end

local function u16(s, i) local a, b = s:byte(i, i + 1) return a + b * 256 end
local function u32(s, i) local a, b, c, d = s:byte(i, i + 3) return a + b * 256 + c * 65536 + d * 16777216 end

-- WAV-Datei laden und leiser machen. Gibt einen Puffer zurück oder nil,
-- wenn das Format nicht passt (dann wird die Datei normal abgespielt).
local function load_scaled(path, factor)
    local f = io.open(path, "rb")
    if not f then return nil end
    local data = f:read("*a")
    f:close()
    if #data < 44 or data:sub(1, 4) ~= "RIFF" or data:sub(9, 12) ~= "WAVE" then return nil end

    local buf = ffi.new("uint8_t[?]", #data)
    ffi.copy(buf, data, #data)

    -- Blöcke durchgehen: "fmt " (Format) und "data" (Ton) suchen
    local pos, bits, fmt = 13, nil, nil
    while pos + 8 <= #data do
        local id, size = data:sub(pos, pos + 3), u32(data, pos + 4)
        local body = pos + 8
        if id == "fmt " then
            fmt = u16(data, body)
            bits = u16(data, body + 14)
        elseif id == "data" then
            if bits == nil then return nil end
            if body - 1 + size > #data then size = #data - (body - 1) end
            local isPcm = (fmt == 1 or fmt == 0xFFFE)
            if isPcm and bits == 16 then
                local s = ffi.cast("int16_t*", buf + (body - 1))
                for i = 0, math.floor(size / 2) - 1 do
                    s[i] = math.floor(s[i] * factor)
                end
            elseif isPcm and bits == 8 then
                local s = buf + (body - 1)
                for i = 0, size - 1 do
                    s[i] = math.floor((s[i] - 128) * factor) + 128
                end
            elseif fmt == 3 and bits == 32 then
                local s = ffi.cast("float*", buf + (body - 1))
                for i = 0, math.floor(size / 4) - 1 do
                    s[i] = s[i] * factor
                end
            else
                return nil
            end
            return buf
        end
        pos = body + size + (size % 2)
    end
    return nil
end

local function play()
    local path = (sound_path ~= nil and sound_path ~= "") and sound_path or DEFAULT_SOUND
    if volume <= 0 then return end
    if volume >= 100 then
        winmm.PlaySoundW(wide(path), nil, SND_FILENAME + SND_ASYNC)
        playing = nil
        return
    end
    local ok, buf = pcall(load_scaled, path, volume / 100)
    if ok and buf then
        winmm.PlaySoundW(buf, nil, SND_MEMORY + SND_ASYNC + SND_NODEFAULT)
        playing = buf   -- erst nach dem Start ersetzen, der alte Ton ist dann gestoppt
    else
        winmm.PlaySoundW(wide(path), nil, SND_FILENAME + SND_ASYNC)
        playing = nil
    end
end

local function start_replay_buffer()
    if auto_replay and not obs.obs_frontend_replay_buffer_active() then
        obs.obs_frontend_replay_buffer_start()
    end
end

local function on_event(event)
    if event == obs.OBS_FRONTEND_EVENT_REPLAY_BUFFER_SAVED then
        play()
    elseif event == obs.OBS_FRONTEND_EVENT_FINISHED_LOADING then
        start_replay_buffer()
    end
end

-- Sprache wie in OBS: Deutsch, sonst Englisch
local function tr(german, english)
    local ok, locale = pcall(function() return obs.obs_get_locale() end)
    if ok and type(locale) == "string" and locale:sub(1, 2) ~= "de" then return english end
    return german
end

function script_description()
    return tr("<b>Clip-Ton</b><br>Spielt einen Ton ab, sobald ein Replay-Clip gespeichert wurde, "
        .. "und startet den Replaypuffer automatisch mit OBS.",
        "<b>Clip sound</b><br>Plays a sound as soon as a replay clip has been saved, "
        .. "and starts the replay buffer automatically with OBS.")
end

function script_properties()
    local props = obs.obs_properties_create()
    obs.obs_properties_add_path(props, "sound", tr("Ton (.wav)", "Sound (.wav)"), obs.OBS_PATH_FILE, tr("WAV-Dateien (*.wav)", "WAV files (*.wav)"), "C:\\Windows\\Media")
    obs.obs_properties_add_int_slider(props, "volume", tr("Lautstärke (%)", "Volume (%)"), 0, 100, 1)
    obs.obs_properties_add_button(props, "test", tr("Ton testen", "Test sound"), function() play() return false end)
    obs.obs_properties_add_bool(props, "auto_replay",
        tr("Replaypuffer beim Start von OBS automatisch starten", "Start the replay buffer automatically when OBS starts"))
    return props
end

function script_defaults(settings)
    DEFAULT_SOUND = default_sound()
    obs.obs_data_set_default_string(settings, "sound", DEFAULT_SOUND)
    obs.obs_data_set_default_bool(settings, "auto_replay", true)
    obs.obs_data_set_default_int(settings, "volume", 100)
end

function script_update(settings)
    sound_path = obs.obs_data_get_string(settings, "sound")
    volume = obs.obs_data_get_int(settings, "volume")
    auto_replay = obs.obs_data_get_bool(settings, "auto_replay")
end

function script_load(settings)
    obs.obs_frontend_add_event_callback(on_event)
end
