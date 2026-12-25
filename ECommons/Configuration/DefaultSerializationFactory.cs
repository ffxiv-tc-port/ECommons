using ECommons.ImGuiMethods;
using ECommons.Logging;
using ECommons.Reflection;
using Newtonsoft.Json;
using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace ECommons.Configuration;
/// <summary>
/// Extend this class and override existing methods to create your own serialization factory.
/// </summary>
public class DefaultSerializationFactory : ISerializationFactory
{
    public virtual string DefaultConfigFileName => "DefaultConfig.json";
    public virtual bool IsBinary => false;

    /// <summary>
    /// Deserialization method.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="inputData"></param>
    /// <returns></returns>
    public virtual T? Deserialize<T>(string inputData)
    {
        var type = typeof(T).GetFieldPropertyUnion("JsonSerializerSettings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        JsonSerializerSettings settings;
        if(type != null && type.GetValue(null) is JsonSerializerSettings s)
        {
            settings = s;
            PluginLog.Verbose($"Using JSON serializer settings from object to perform deserialization");
        }
        else
        {
            settings = new JsonSerializerSettings()
            {
                ObjectCreationHandling = ObjectCreationHandling.Replace,
            };
        }
        return JsonConvert.DeserializeObject<T>(inputData, settings);
    }

    public virtual T? Deserialize<T>(byte[] inputData)
    {
        return Deserialize<T>(Encoding.UTF8.GetString(inputData));
    }

    public virtual byte[] ReadFileAsBin(string fullPath)
    {
        return File.ReadAllBytes(fullPath);
    }

    public virtual string ReadFileAsText(string fullPath)
    {
        return File.ReadAllText(fullPath, Encoding.UTF8);
    }

    public virtual bool FileExists(string fullPath)
    {
        return File.Exists(fullPath);
    }

    /// <summary>
    /// Serialization method
    /// </summary>
    /// <param name="config"></param>
    /// <param name="prettyPrint">A parameter that informs serializar that pretty-print should be used, if possible.</param>
    /// <returns></returns>
    public virtual string Serialize(object config, bool prettyPrint)
    {
        var type = config.GetType().GetFieldPropertyUnion("JsonSerializerSettings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        JsonSerializerSettings settings;
        if(type != null && type.GetValue(null) is JsonSerializerSettings s)
        {
            settings = s;
            PluginLog.Verbose($"Using JSON serializer settings from object to perform serialization");
        }
        else
        {
            settings = new JsonSerializerSettings()
            {
                Formatting = prettyPrint ? Formatting.Indented : Formatting.None,
                DefaultValueHandling = config.GetType().IsDefined(typeof(IgnoreDefaultValueAttribute), false) ? DefaultValueHandling.Ignore : DefaultValueHandling.Include
            };
        }
        return SerializeReusingBuffer(config, settings);
    }

    // Keeps the character buffer between calls (one per factory, at most about 5 MB).
    private const int MaxRetainedChars = 1 << 21;
    private StringBuilder? spareBuilder;

    /// <summary>Same text as <c>JsonConvert.SerializeObject(config, settings)</c>; only the returned string is newly allocated once the buffer has grown to the config's size. Thread safe.</summary>
    private string SerializeReusingBuffer(object config, JsonSerializerSettings settings)
    {
        var serializer = JsonSerializer.CreateDefault(settings);
        var sb = Interlocked.Exchange(ref spareBuilder, null) ?? new StringBuilder(256);
        var capacity = sb.Capacity;
        var sw = new StringWriter(sb, CultureInfo.InvariantCulture);
        using(var jsonWriter = new JsonTextWriter(sw))
        {
            jsonWriter.Formatting = serializer.Formatting;
            serializer.Serialize(jsonWriter, config, null);
        }
        var result = sb.ToString();
        var length = sb.Length;
        if(length <= MaxRetainedChars)
        {
            // Clear() keeps the array only while the builder is still one chunk; once it grew past its capacity it has several.
            if(length > capacity) sb = new StringBuilder(length + length / 8);
            else sb.Clear();
            Volatile.Write(ref spareBuilder, sb);
        }
        return result;
    }

    public string Serialize(object config)
    {
        return Serialize(config, false);
    }

    public virtual byte[] SerializeAsBin(object config)
    {
        return Encoding.UTF8.GetBytes(Serialize(config));
    }

    /// <summary>
    /// Writes <paramref name="data"/> as UTF-8 with BOM (same bytes as <c>File.WriteAllText(path, data, Encoding.UTF8)</c>)
    /// to <c>&lt;fullPath&gt;.new</c>, flushes it to disk, then replaces <paramref name="fullPath"/>.
    /// </summary>
    public virtual void WriteFile(string fullPath, string data)
    {
        var antiCorruptionPath = PrepareAntiCorruptionPath(fullPath);
        WriteDurably(antiCorruptionPath, data ?? "");
        File.Move(antiCorruptionPath, fullPath, true);
    }

    /// <summary>
    /// Writes <paramref name="data"/> to <c>&lt;fullPath&gt;.new</c>, flushes it to disk, then replaces <paramref name="fullPath"/>.
    /// </summary>
    public virtual void WriteFile(string fullPath, byte[] data)
    {
        var antiCorruptionPath = PrepareAntiCorruptionPath(fullPath);
        ArgumentNullException.ThrowIfNull(data);
        WriteDurably(antiCorruptionPath, [], data);
        File.Move(antiCorruptionPath, fullPath, true);
    }

    private static string PrepareAntiCorruptionPath(string fullPath)
    {
        var antiCorruptionPath = $"{fullPath}.new";
        if(File.Exists(antiCorruptionPath))
        {
            var saveTo = $"{antiCorruptionPath}.{DateTimeOffset.Now.ToUnixTimeMilliseconds()}";
            PluginLog.Warning($"Detected unsuccessfully saved file {antiCorruptionPath}: moving to {saveTo}");
            Notify.Warning("Detected unsuccessfully saved configuration file.");
            File.Move(antiCorruptionPath, saveTo);
            PluginLog.Warning($"Success. Please manually check {saveTo} file contents.");
        }
        return antiCorruptionPath;
    }

    // Without Flush(true) the rename can reach the disk before the data does: after a power loss the
    // config file keeps its new length but reads back as all NUL, which deserializes to null.
    // FileMode/FileShare match File.WriteAllText/WriteAllBytes, so readers see no difference.
    private static void WriteDurably(string path, ReadOnlySpan<byte> preamble, ReadOnlySpan<byte> body)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        fs.Write(preamble);
        fs.Write(body);
        fs.Flush(true);
    }

    // Same bytes as Encoding.UTF8.Preamble + Encoding.UTF8.GetBytes(text), encoded in slices so the file never
    // needs a byte array of its own size.
    private static void WriteDurably(string path, string text)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        fs.Write(Encoding.UTF8.Preamble);
        var encoder = Encoding.UTF8.GetEncoder();
        Span<byte> buffer = stackalloc byte[4096];
        var chars = text.AsSpan();
        var completed = false;
        while(!completed)
        {
            encoder.Convert(chars, buffer, true, out var charsUsed, out var bytesUsed, out completed);
            fs.Write(buffer[..bytesUsed]);
            chars = chars[charsUsed..];
        }
        fs.Flush(true);
    }
}
