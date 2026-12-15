using ECommons.Logging;
using System;
using System.IO;
using System.Threading;

namespace ECommons.Configuration;

// 本檔假設與契約：
// ①BackupUnreadable 永不擲例外：它在插件載入路徑上，擲出＝整個插件載入失敗。
// ②既有備份永不覆寫（CreateNew）；同內容只留一份（逐位元組比對既有 <檔名>.bad-*）。
// ③同一個 ECommons 組件內的備份以鎖序列化；跨插件同時備份同一檔最多多一份同內容備份，不會擲。
internal static class ConfigFileSafety
{
    private static readonly object BackupLock = new();

    /// <summary>
    /// Copies an unreadable configuration file to <c>&lt;path&gt;.bad-yyyyMMdd-HHmmss-fff</c> and logs where it went.
    /// Returns the backup file name (an existing identical backup counts), or null if it could not be made.
    /// </summary>
    internal static string? BackupUnreadable(string path, Func<DateTime>? now = null)
    {
        var name = Path.GetFileName(path);
        try
        {
            lock(BackupLock)
            {
                var backup = CreateBackup(path, now ?? (() => DateTime.Now), out var reused);
                PluginLog.Information(reused
                    ? $"[EzConfig] 設定檔 {name} 是空的或無法辨識，這次使用預設值；之後存檔會用預設值整份覆寫原檔。相同內容先前已備份為 {backup}，這次不再另存。"
                    : $"[EzConfig] 設定檔 {name} 是空的或無法辨識，這次使用預設值；之後存檔會用預設值整份覆寫原檔。原檔已備份為 {backup}。");
                return Path.GetFileName(backup);
            }
        }
        catch(Exception e)
        {
            try
            {
                PluginLog.Warning($"[EzConfig] 設定檔 {name} 是空的或無法辨識，這次使用預設值；之後存檔會用預設值整份覆寫原檔。備份原檔失敗（{e.GetType().Name}: {e.Message}）。");
            }
            catch { }
            return null;
        }
    }

    private static string CreateBackup(string path, Func<DateTime> now, out bool reused)
    {
        var original = File.ReadAllBytes(path);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var name = Path.GetFileName(path);
        foreach(var old in new DirectoryInfo(dir).EnumerateFiles(name + ".bad-*"))
        {
            if(old.Length != original.Length)
                continue;
            try
            {
                if(File.ReadAllBytes(old.FullName).AsSpan().SequenceEqual(original))
                {
                    reused = true;
                    return old.FullName;
                }
            }
            // Another plugin may still be writing that backup; worst case is one more identical copy.
            catch(IOException)
            {
            }
        }
        var stamp = Path.Combine(dir, $"{name}.bad-{now():yyyyMMdd-HHmmss-fff}");
        for(var i = 0; ; i++)
        {
            var candidate = i == 0 ? stamp : $"{stamp}-{i}";
            try
            {
                using var fs = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                fs.Write(original);
                fs.Flush(true);
                reused = false;
                return candidate;
            }
            catch(IOException) when(i < 9 && File.Exists(candidate))
            {
            }
        }
    }

    private const long SlowSaveThresholdMs = 100;
    private const long SlowSaveLogIntervalMs = 10 * 60 * 1000;
    private static long LastSlowSaveLog = long.MinValue;

    /// <summary>Logs at most one Information line per <see cref="SlowSaveLogIntervalMs"/> for saves slower than the threshold. Never throws.</summary>
    internal static void ReportSlowSave(string path, TimeSpan elapsed)
    {
        try
        {
            if(elapsed.TotalMilliseconds < SlowSaveThresholdMs) return;
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref LastSlowSaveLog);
            if(last != long.MinValue && now - last < SlowSaveLogIntervalMs) return;
            if(Interlocked.CompareExchange(ref LastSlowSaveLog, now, last) != last) return;
            var size = File.Exists(path) ? new FileInfo(path).Length : -1;
            PluginLog.Information($"[EzConfig] 存檔 {Path.GetFileName(path)}（{size} 位元組）花了 {elapsed.TotalMilliseconds:F0} ms（含寫入磁碟）；{SlowSaveLogIntervalMs / 60000} 分鐘內不再重複這行。");
        }
        catch { }
    }
}
