using ECommons.Automation.NeoTaskManager;
using ECommons.Logging;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ECommons.Diagnostics;

/// <summary>
/// Opt-in Warning line that names which <see cref="TaskManager"/> task timed out and what gets discarded with it.
/// </summary>
/// <remarks>
/// Not enabled by default; call <see cref="Attach"/> per TaskManager.
/// Stays at Warning (the anonymous line it replaces is Warning) and never uses DuoLog, which prints to chat.
/// <c>remainingTimeMS</c> is a <c>ref</c>: writing it would silently extend the timeout, so it is only read.
/// </remarks>
public static class TaskTimeoutLog
{
    /// <summary>
    /// Hooks the timeout description onto <paramref name="taskManager"/> and returns the same instance.
    /// </summary>
    /// <remarks>
    /// Edits the TaskManager's own <c>DefaultConfiguration</c>, not the object passed to its constructor.
    /// <c>TimeoutSilently = true</c> suppresses ECommons' anonymous Warning; this relies on no task
    /// setting <c>ExecuteDefaultConfigurationEvents</c> to false (that task would time out with no line at all).
    /// </remarks>
    public static TaskManager Attach(TaskManager taskManager, string tag, Func<TaskManagerTask, string>? describeState = null)
    {
        taskManager.DefaultConfiguration.TimeoutSilently = true;
        taskManager.DefaultConfiguration.OnTaskTimeout += (TaskManagerTask task, ref long remainingTimeMS) =>
        {
            // A task with its own handler prints from there; do not print twice.
            if(task.Configuration?.OnTaskTimeout != null) return;
            Report(taskManager, tag, task, describeState);
        };
        return taskManager;
    }

    /// <summary>Writes the timeout Warning. Tasks with their own timeout handler call this from it to keep the line.</summary>
    public static void Report(TaskManager taskManager, string tag, TaskManagerTask task, Func<TaskManagerTask, string>? describeState = null)
    {
        var limit = task.Configuration?.TimeLimitMS ?? taskManager.DefaultConfiguration.TimeLimitMS;
        var abort = task.Configuration?.AbortOnTimeout ?? taskManager.DefaultConfiguration.AbortOnTimeout ?? true;
        PluginLog.Warning(
            $"[{tag}] 任務逾時：{Describe(task)}，上限 {(limit.HasValue ? limit.Value.ToString() : "?")} ms" +
            (abort ? Discarded(taskManager) : "，只丟棄這一步，其餘任務繼續。")
            + State(describeState, task));
    }

    // The timeout handler runs before Abort(), so Tasks/Stack are still complete here; read only.
    private static string Discarded(TaskManager taskManager)
    {
        var pending = new List<TaskManagerTask>(taskManager.Tasks);
        if(taskManager.IsStackActive) pending.AddRange(taskManager.Stack);
        if(pending.Count == 0) return "，整條任務佇列會被中止（後面沒有別的待辦，等於只丟掉這一步）。";
        const int MaxNames = 10;
        var shown = string.Join("、", pending.Take(MaxNames).Select(ShortName));
        var tail = pending.Count > MaxNames ? "…" : "";
        return $"，整條任務佇列會被中止，後面 {pending.Count} 步一併丟掉：{shown}{tail}。";
    }

    // Compiler-shaped names keep only the enclosing method; "Class.Method#b__N" stays as is (the index is the only distinguishing part).
    private static string ShortName(TaskManagerTask task)
    {
        var name = task.Name ?? "";
        if(name.StartsWith('<') && TryGetEnclosingMethod(name, out var enclosing)) return $"{enclosing}() 內的匿名步驟";
        return name.Length == 0 ? "(未具名)" : name;
    }

    // A failing snapshot must not take the timeout line down with it.
    private static string State(Func<TaskManagerTask, string>? describeState, TaskManagerTask task)
    {
        if(describeState == null) return "";
        try
        {
            var state = describeState(task);
            return string.IsNullOrEmpty(state) ? "" : " " + state;
        }
        catch(Exception e)
        {
            return $" 現場快照讀取失敗：{e.Message}";
        }
    }

    /// <summary>Describes a task as readably as possible: which method or type, not which line.</summary>
    public static string Describe(TaskManagerTask task)
    {
        var name = task.Name ?? "";
        var location = task.Location ?? "";
        if(TryGetEnclosingMethod(name, out var enclosing))
        {
            // A lambda's Location is the compiler's <>c / <>c__DisplayClassN_M: noise.
            return location.StartsWith("<>", StringComparison.Ordinal)
                ? $"{enclosing}() 內的匿名步驟 [{name}]"
                : $"{enclosing}() 內的匿名步驟 [{name}@{location}]";
        }
        return location.StartsWith("<>", StringComparison.Ordinal) ? $"[{name}]" : $"[{name}@{location}]";
    }

    // Accepts "Class.Method#b__N" (lambda names from this ECommons) and the raw "<Method>b__N" form.
    // Requires the "b__" too: named tasks may contain '#'.
    private static bool TryGetEnclosingMethod(string name, out string enclosing)
    {
        enclosing = "";
        if(name.Length >= 3 && name[0] == '<')
        {
            var end = name.IndexOf('>');
            if(end <= 1) return false;
            enclosing = name.Substring(1, end - 1);
            return true;
        }
        var hash = name.IndexOf("#b__", StringComparison.Ordinal);
        if(hash <= 0) return false;
        enclosing = name[..hash];
        return true;
    }
}
