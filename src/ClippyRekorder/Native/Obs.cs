using System.Runtime.InteropServices;

namespace ClippyRekorder.Native;

/// <summary>
/// Die Funktionen aus libobs (obs.dll), die wir brauchen, Namen wie in OBS. Direkt statt über eine Bibliothek: So lassen sich alle Quellen,
/// Filter und Encoder mit genau den Einstellungen aus OBS anlegen, auch die, für die es keine fertige Klasse gibt.
/// Zeiger sind überall <see cref="nint"/>.
/// </summary>
internal static unsafe partial class Obs
{
    private const string Lib = "obs";

    /// <summary>So viele Kanäle hat jeder Ton in OBS höchstens (MAX_AUDIO_CHANNELS).</summary>
    public const int AudioChannels = 8;

    /// <summary>So viele Tonspuren kann ein Clip haben (MAX_AUDIO_MIXES).</summary>
    public const int Tracks = 6;

    /// <summary>Vor dem ersten Aufruf: Unter Linux (nur zum Testen) heißt die Bibliothek anders.</summary>
    public static void Prepare()
    {
        if (OperatingSystem.IsLinux())
        {
            NativeLibrary.SetDllImportResolver(typeof(Obs).Assembly, (name, _, _) => name == Lib ? NativeLibrary.Load("libobs.so.30") : 0);
        }
    }

    // ---------- Start und Ende ----------

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_startup(string locale, string? moduleConfigPath, nint store);

    [LibraryImport(Lib)]
    public static partial void obs_shutdown();

    [LibraryImport(Lib)]
    private static partial nint obs_get_version_string();

    public static string Version => Text(obs_get_version_string());

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial void obs_add_data_path(string path);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int obs_open_module(out nint module, string path, string dataPath);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_init_module(nint module);

    [LibraryImport(Lib)]
    public static partial void obs_post_load_modules();

    [LibraryImport(Lib)]
    public static partial void base_set_log_handler(delegate* unmanaged[Cdecl]<int, byte*, nint, nint, void> handler, nint param);

    [LibraryImport(Lib)]
    public static partial void base_set_crash_handler(delegate* unmanaged[Cdecl]<byte*, nint, nint, void> handler, nint param);

    [LibraryImport(Lib)]
    private static partial void dstr_vprintf(DStr* target, byte* format, nint args);

    [LibraryImport(Lib)]
    private static partial void bfree(nint memory);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_wait_for_destroy_queue();

    // ---------- Bild und Ton ----------

    [LibraryImport(Lib)]
    public static partial int obs_reset_video(ref VideoInfo info);

    /// <summary>Helligkeit in nits: normales Weiß und das hellste, was HDR darf. Ohne das ist ein HDR-Bild schwarz.</summary>
    [LibraryImport(Lib)]
    public static partial void obs_set_video_levels(float sdrWhite, float hdrPeak);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_reset_audio2(ref AudioInfo info);

    [LibraryImport(Lib)]
    public static partial nint obs_get_video();

    [LibraryImport(Lib)]
    public static partial nint obs_get_audio();

    [LibraryImport(Lib)]
    public static partial uint obs_get_total_frames();

    [LibraryImport(Lib)]
    public static partial uint obs_get_lagged_frames();

    [LibraryImport(Lib)]
    public static partial uint video_output_get_skipped_frames(nint video);

    [LibraryImport(Lib)]
    public static partial uint video_output_get_total_frames(nint video);

    // ---------- Einstellungen (obs_data) ----------

    [LibraryImport(Lib)]
    public static partial nint obs_data_create();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_data_create_from_json(string json);

    [LibraryImport(Lib)]
    public static partial nint obs_data_get_json_with_defaults(nint data);

    [LibraryImport(Lib)]
    public static partial nint obs_data_get_json(nint data);

    [LibraryImport(Lib)]
    public static partial nint obs_data_get_defaults(nint data);

    [LibraryImport(Lib)]
    public static partial void obs_data_apply(nint target, nint data);

    [LibraryImport(Lib)]
    public static partial void obs_data_release(nint data);

    // ---------- Quellen und Filter ----------

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_source_create(string id, string name, nint settings, nint hotkeys);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_source_create_private(string id, string name, nint settings);

    [LibraryImport(Lib)]
    public static partial void obs_source_release(nint source);

    [LibraryImport(Lib)]
    public static partial void obs_source_update(nint source, nint settings);

    /// <summary>Wie <see cref="obs_source_update"/>, aber was nicht mehr drinsteht, fällt auf den Standard zurück.</summary>
    [LibraryImport(Lib)]
    public static partial void obs_source_reset_settings(nint source, nint settings);

    [LibraryImport(Lib)]
    public static partial nint obs_source_get_settings(nint source);

    [LibraryImport(Lib)]
    public static partial void obs_source_filter_add(nint source, nint filter);

    [LibraryImport(Lib)]
    public static partial void obs_source_filter_remove(nint source, nint filter);

    [LibraryImport(Lib)]
    public static partial void obs_source_set_enabled(nint source, [MarshalAs(UnmanagedType.U1)] bool enabled);

    [LibraryImport(Lib)]
    public static partial void obs_source_set_volume(nint source, float volume);

    [LibraryImport(Lib)]
    public static partial void obs_source_set_muted(nint source, [MarshalAs(UnmanagedType.U1)] bool muted);

    [LibraryImport(Lib)]
    public static partial void obs_source_set_audio_mixers(nint source, uint mixers);

    [LibraryImport(Lib)]
    public static partial void obs_source_set_sync_offset(nint source, long nanoseconds);

    [LibraryImport(Lib)]
    public static partial void obs_source_set_balance_value(nint source, float balance);

    [LibraryImport(Lib)]
    public static partial uint obs_source_get_flags(nint source);

    [LibraryImport(Lib)]
    public static partial void obs_source_set_flags(nint source, uint flags);

    [LibraryImport(Lib)]
    public static partial nint obs_source_get_proc_handler(nint source);

    [LibraryImport(Lib)]
    public static partial void obs_set_output_source(uint channel, nint source);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool obs_enum_input_types2(nuint index, out nint id, out nint unversioned);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool obs_enum_filter_types(nuint index, out nint id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial uint obs_get_source_output_flags(string id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint obs_source_get_display_name(string id);

    [LibraryImport(Lib)]
    public static partial nint obs_source_properties(nint source);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_get_source_defaults(string id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_get_source_properties(string id);

    // ---------- Szene ----------

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_scene_create(string name);

    [LibraryImport(Lib)]
    public static partial nint obs_scene_get_source(nint scene);

    [LibraryImport(Lib)]
    public static partial void obs_scene_release(nint scene);

    [LibraryImport(Lib)]
    public static partial nint obs_scene_add(nint scene, nint source);

    [LibraryImport(Lib)]
    public static partial void obs_sceneitem_remove(nint item);

    [LibraryImport(Lib)]
    public static partial void obs_sceneitem_set_bounds_type(nint item, int type);

    [LibraryImport(Lib)]
    public static partial void obs_sceneitem_set_bounds(nint item, ref Vec2 bounds);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_sceneitem_set_visible(nint item, [MarshalAs(UnmanagedType.U1)] bool visible);

    [StructLayout(LayoutKind.Sequential)]
    public record struct Crop(int Left, int Top, int Right, int Bottom);

    [LibraryImport(Lib)]
    public static partial void obs_sceneitem_set_crop(nint item, ref Crop crop);

    /// <summary>0 = ganz hinten</summary>
    [LibraryImport(Lib)]
    public static partial void obs_sceneitem_set_order_position(nint item, int position);

    // ---------- Bild ansehen (Peek), alles nur zwischen enter und leave ----------

    /// <summary>GS_BGRA</summary>
    public const int FormatBgra = 5;

    [LibraryImport(Lib)]
    public static partial void obs_enter_graphics();

    [LibraryImport(Lib)]
    public static partial void obs_leave_graphics();

    [LibraryImport(Lib)]
    public static partial uint obs_source_get_width(nint source);

    [LibraryImport(Lib)]
    public static partial uint obs_source_get_height(nint source);

    [LibraryImport(Lib)]
    public static partial void obs_source_video_render(nint source);

    [LibraryImport(Lib)]
    public static partial nint gs_texrender_create(int format, int depth);

    [LibraryImport(Lib)]
    public static partial void gs_texrender_destroy(nint render);

    [LibraryImport(Lib)]
    public static partial void gs_texrender_reset(nint render);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool gs_texrender_begin(nint render, uint width, uint height);

    [LibraryImport(Lib)]
    public static partial void gs_texrender_end(nint render);

    [LibraryImport(Lib)]
    public static partial nint gs_texrender_get_texture(nint render);

    [LibraryImport(Lib)]
    public static partial nint gs_stagesurface_create(uint width, uint height, int format);

    [LibraryImport(Lib)]
    public static partial void gs_stagesurface_destroy(nint surface);

    [LibraryImport(Lib)]
    public static partial void gs_stage_texture(nint surface, nint texture);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool gs_stagesurface_map(nint surface, out byte* data, out uint line);

    [LibraryImport(Lib)]
    public static partial void gs_stagesurface_unmap(nint surface);

    [LibraryImport(Lib)]
    public static partial void gs_clear(uint what, float* color, float depth, byte stencil);

    [LibraryImport(Lib)]
    public static partial void gs_ortho(float left, float right, float top, float bottom, float near, float far);

    [LibraryImport(Lib)]
    public static partial void gs_blend_state_push();

    [LibraryImport(Lib)]
    public static partial void gs_blend_state_pop();

    [LibraryImport(Lib)]
    public static partial void gs_blend_function(int source, int target);

    // ---------- Pegel ----------

    [LibraryImport(Lib)]
    public static partial nint obs_volmeter_create(int faderType);

    [LibraryImport(Lib)]
    public static partial void obs_volmeter_destroy(nint meter);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_volmeter_attach_source(nint meter, nint source);

    [LibraryImport(Lib)]
    public static partial void obs_volmeter_add_callback(nint meter, delegate* unmanaged[Cdecl]<nint, float*, float*, float*, void> callback, nint param);

    [LibraryImport(Lib)]
    public static partial void obs_volmeter_remove_callback(nint meter, delegate* unmanaged[Cdecl]<nint, float*, float*, float*, void> callback, nint param);

    // ---------- Encoder ----------

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool obs_enum_encoder_types(nuint index, out nint id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint obs_encoder_get_display_name(string id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint obs_get_encoder_codec(string id);

    /// <summary>0 = Ton, 1 = Bild.</summary>
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int obs_get_encoder_type(string id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial uint obs_get_encoder_caps(string id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_encoder_defaults(string id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_get_encoder_properties(string id);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_video_encoder_create(string id, string name, nint settings, nint hotkeys);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_audio_encoder_create(string id, string name, nint settings, nuint track, nint hotkeys);

    [LibraryImport(Lib)]
    public static partial void obs_encoder_set_video(nint encoder, nint video);

    [LibraryImport(Lib)]
    public static partial void obs_encoder_set_audio(nint encoder, nint audio);

    [LibraryImport(Lib)]
    public static partial void obs_encoder_release(nint encoder);

    // ---------- Ausgabe (Replaypuffer) ----------

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_output_create(string id, string name, nint settings, nint hotkeys);

    [LibraryImport(Lib)]
    public static partial void obs_output_release(nint output);

    [LibraryImport(Lib)]
    public static partial void obs_output_update(nint output, nint settings);

    [LibraryImport(Lib)]
    public static partial void obs_output_set_video_encoder(nint output, nint encoder);

    [LibraryImport(Lib)]
    public static partial void obs_output_set_audio_encoder(nint output, nint encoder, nuint index);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_output_start(nint output);

    [LibraryImport(Lib)]
    public static partial void obs_output_stop(nint output);

    [LibraryImport(Lib)]
    public static partial void obs_output_force_stop(nint output);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_output_active(nint output);

    [LibraryImport(Lib)]
    public static partial nint obs_output_get_proc_handler(nint output);

    [LibraryImport(Lib)]
    public static partial nint obs_output_get_signal_handler(nint output);

    [LibraryImport(Lib)]
    public static partial nint obs_output_get_last_error(nint output);

    [LibraryImport(Lib)]
    public static partial int obs_output_get_total_frames(nint output);

    // ---------- Aufrufe und Meldungen ----------

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool proc_handler_call(nint handler, string name, ref CallData data);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial void signal_handler_connect(nint handler, string signal, delegate* unmanaged[Cdecl]<nint, nint, void> callback, nint param);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial void signal_handler_disconnect(nint handler, string signal, delegate* unmanaged[Cdecl]<nint, nint, void> callback, nint param);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool calldata_get_data(ref CallData data, string name, byte* target, nuint size);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool calldata_get_string(ref CallData data, string name, out nint text);

    // ---------- Tasten ----------

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nuint obs_hotkey_register_frontend(string name, string description, delegate* unmanaged[Cdecl]<nint, nuint, nint, byte, void> callback, nint param);

    [LibraryImport(Lib)]
    public static partial void obs_hotkey_load_bindings(nuint id, KeyCombination* keys, nuint count);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int obs_key_from_name(string name);

    // ---------- Eigenschaften: daraus baut Clippy seine Einstellseiten ----------

    [LibraryImport(Lib)]
    public static partial void obs_properties_destroy(nint properties);

    [LibraryImport(Lib)]
    public static partial nint obs_properties_first(nint properties);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint obs_properties_get(nint properties, string name);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_property_modified(nint property, nint settings);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_property_next(ref nint property);

    [LibraryImport(Lib)]
    public static partial nint obs_property_name(nint property);

    [LibraryImport(Lib)]
    public static partial nint obs_property_description(nint property);

    [LibraryImport(Lib)]
    public static partial nint obs_property_long_description(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_get_type(nint property);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_property_enabled(nint property);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_property_visible(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_int_min(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_int_max(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_int_step(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_int_type(nint property);

    [LibraryImport(Lib)]
    public static partial nint obs_property_int_suffix(nint property);

    [LibraryImport(Lib)]
    public static partial double obs_property_float_min(nint property);

    [LibraryImport(Lib)]
    public static partial double obs_property_float_max(nint property);

    [LibraryImport(Lib)]
    public static partial double obs_property_float_step(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_float_type(nint property);

    [LibraryImport(Lib)]
    public static partial nint obs_property_float_suffix(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_text_type(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_path_type(nint property);

    [LibraryImport(Lib)]
    public static partial nint obs_property_path_filter(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_list_type(nint property);

    [LibraryImport(Lib)]
    public static partial int obs_property_list_format(nint property);

    [LibraryImport(Lib)]
    public static partial nuint obs_property_list_item_count(nint property);

    [LibraryImport(Lib)]
    public static partial nint obs_property_list_item_name(nint property, nuint index);

    [LibraryImport(Lib)]
    public static partial nint obs_property_list_item_string(nint property, nuint index);

    [LibraryImport(Lib)]
    public static partial long obs_property_list_item_int(nint property, nuint index);

    [LibraryImport(Lib)]
    public static partial double obs_property_list_item_float(nint property, nuint index);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_property_list_item_bool(nint property, nuint index);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool obs_property_list_item_disabled(nint property, nuint index);

    [LibraryImport(Lib)]
    public static partial int obs_property_group_type(nint property);

    [LibraryImport(Lib)]
    public static partial nint obs_property_group_content(nint property);

    // ---------- Bequemer ----------

    public static string Text(nint utf8) => Marshal.PtrToStringUTF8(utf8) ?? "";

    /// <summary>Setzt eine Meldung aus dem OBS-Protokoll zusammen (wie printf).</summary>
    public static string Format(byte* format, nint args)
    {
        var text = default(DStr);
        dstr_vprintf(&text, format, args);
        var result = Text(text.Array);
        bfree(text.Array);
        return result;
    }

    public static string SourceName(string id) => Text(obs_source_get_display_name(id));

    public static string EncoderName(string id) => Text(obs_encoder_get_display_name(id));

    public static string EncoderCodec(string id) => Text(obs_get_encoder_codec(id));

    public static IEnumerable<string> InputTypes()
    {
        for (nuint i = 0; obs_enum_input_types2(i, out var id, out _); i++)
        {
            yield return Text(id);
        }
    }

    public static IEnumerable<string> FilterTypes()
    {
        for (nuint i = 0; obs_enum_filter_types(i, out var id); i++)
        {
            yield return Text(id);
        }
    }

    public static IEnumerable<string> EncoderTypes()
    {
        for (nuint i = 0; obs_enum_encoder_types(i, out var id); i++)
        {
            yield return Text(id);
        }
    }

    /// <summary>Ruft eine Funktion einer Quelle oder Ausgabe auf. <paramref name="read"/> liest die Antwort.</summary>
    public static bool Call(nint handler, string name, ReadAnswer? read = null)
    {
        var data = default(CallData);
        try
        {
            var ok = proc_handler_call(handler, name, ref data);
            if (ok)
            {
                read?.Invoke(ref data);
            }

            return ok;
        }
        finally
        {
            bfree(data.Stack);
        }
    }

    public delegate void ReadAnswer(ref CallData data);

    public static bool AnswerBool(ref CallData data, string name)
    {
        byte value = 0;
        return calldata_get_data(ref data, name, &value, 1) && value != 0;
    }

    public static string AnswerText(ref CallData data, string name) =>
        calldata_get_string(ref data, name, out var text) ? Text(text) : "";

    [StructLayout(LayoutKind.Sequential)]
    private struct DStr
    {
        public nint Array;
        public nuint Length, Capacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CallData
    {
        public nint Stack;
        public nuint Size, Capacity;
        public byte Fixed;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Vec2
    {
        public float X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyCombination
    {
        public uint Modifiers;
        public int Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioInfo
    {
        public uint SamplesPerSecond;
        public int Speakers;
        public uint MaxBufferingMs;
        public byte FixedBuffering;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VideoInfo
    {
        public nint GraphicsModule;
        public uint FpsNum, FpsDen;
        public uint BaseWidth, BaseHeight;
        public uint OutputWidth, OutputHeight;
        public int Format;
        public uint Adapter;
        public byte GpuConversion;
        public int ColorSpace;
        public int Range;
        public int Scale;
    }
}
