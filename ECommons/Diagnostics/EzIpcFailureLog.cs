using ECommons.DalamudServices;
using ECommons.EzIpcManager;
using System;
using System.Collections.Generic;

namespace ECommons.Diagnostics;

/// <summary>
/// Opt-in log for cross-plugin IPC calls that <see cref="SafeWrapper"/> swallowed and answered with default.
/// Without a subscriber to <see cref="EzIPC.OnSafeInvocationException"/> such failures leave no log line at all.
/// </summary>
/// <remarks>
/// Not enabled by default. Every plugin builds its own ECommons, so each plugin must call <see cref="Enable"/> itself.
/// The same message is printed at most once per minute, at Information level.
/// </remarks>
public static class EzIpcFailureLog
{
    private const long ThrottleMs = 60000;

    /// <summary>Upper bound of the throttle table, in case messages unexpectedly diverge.</summary>
    private const int MaxTrackedMessages = 128;

    private static readonly Dictionary<string, long> LastLogged = new();
    private static bool Subscribed;

    /// <summary>Call once from the plugin entry point. Calling it again is a no-op.</summary>
    public static void Enable()
    {
        lock(LastLogged)
        {
            if(Subscribed) return;
            Subscribed = true;
        }
        EzIPC.OnSafeInvocationException += OnSafeInvocationException;
    }

    /// <summary>
    /// Call from Dispose, before <c>ECommonsMain.Dispose()</c>. Calling it again is a no-op.
    /// Skipping it lets handlers pile up across plugin reloads.
    /// </summary>
    public static void Disable()
    {
        lock(LastLogged)
        {
            if(!Subscribed) return;
            Subscribed = false;
            LastLogged.Clear();
        }
        EzIPC.OnSafeInvocationException -= OnSafeInvocationException;
    }

    /// <summary>Reports a failure from an IPC path that does not go through EzIPC. Same throttle and format; never throws.</summary>
    public static void Report(Exception e) => OnSafeInvocationException(e);

    private static void OnSafeInvocationException(Exception e)
    {
        // Runs inside SafeWrapper's catch block: anything thrown here would escape to the IPC caller.
        try
        {
            // IpcNotReadyError's message names <Prefix>.<Method>, so it doubles as the throttle key.
            var detail = $"{e.GetType().Name}: {e.Message}";
            var now = Environment.TickCount64;
            lock(LastLogged)
            {
                if(LastLogged.TryGetValue(detail, out var last) && now - last < ThrottleMs) return;
                if(LastLogged.Count >= MaxTrackedMessages) LastLogged.Clear();
                LastLogged[detail] = now;
            }
            Svc.Log.Information($"[EzIPC] 跨插件 IPC 呼叫失敗，例外已被 SafeWrapper 吞掉並回傳 default 值：{detail}");
        }
        catch
        {
        }
    }
}
