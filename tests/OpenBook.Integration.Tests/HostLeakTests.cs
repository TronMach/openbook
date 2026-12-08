using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A web app a test started and disposed must leave memory (2026-12-08: on GitHub's Linux job, which runs the whole
/// integration suite in one process, every test's app stayed, the heap grew past the runner's memory about half an hour
/// in, and web tests stalled for minutes and failed with cancelled requests). When one stays, the failure names the
/// static field it's reachable from.
/// </summary>
public sealed class HostLeakTests
{
    [Fact]
    public async Task A_disposed_web_app_leaves_nothing_behind()
    {
        var gone = new List<WeakReference>();
        for (var i = 0; i < 2; i++)
            gone.Add(await StartAndDisposeAsync());

        for (var i = 0; i < 5 && gone.Any(g => g.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(200);
        }

        var left = gone.Where(g => g.IsAlive).Select(g => g.Target).OfType<object>().ToList();
        if (left.Count == 0)
            return;
        Assert.Fail($"{left.Count} of {gone.Count} disposed web apps are still in memory."
            + string.Concat(left.Select((app, i) => $"{Environment.NewLine}{Environment.NewLine}App {i + 1}: {StaticRoots.PathTo(app)}")));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> StartAndDisposeAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"openbook-host-leak-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var database = new WebTestDatabase(folder);
        await database.CreateAsync();
        var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(folder, "keys"));
        });
        var services = new WeakReference(app.Services);
        using (var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }))
        {
            (await client.GetAsync("/setup")).Dispose();
            (await client.GetAsync("/login")).Dispose();
        }
        await app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await database.DropAsync();
        TestFolder.Delete(folder);
        return services;
    }
}

/// <summary>
/// Finds how an object is reachable from a static field, by walking every static field of every loaded type and what it
/// refers to (a poor man's gcroot: it doesn't see thread stacks or GC handles, though timers are under static fields).
/// </summary>
internal static class StaticRoots
{
    private const int Limit = 20_000_000;

    public static string PathTo(object target)
    {
        var parents = new Dictionary<object, (object? Parent, string Via)>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            foreach (var type in Types(assembly))
            {
                if (type.ContainsGenericParameters)
                    continue;
                foreach (var field in Fields(type, BindingFlags.Static))
                {
                    if (field.IsLiteral)
                        continue;
                    object? value;
                    try
                    {
                        value = field.GetValue(null);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    Visit(value, null, $"{type.FullName}.{field.Name}");
                }
            }
        }

        while (queue.Count > 0 && parents.Count < Limit)
        {
            var current = queue.Dequeue();
            if (ReferenceEquals(current, target))
                return Describe(current);
            if (current is Array array)
            {
                if (array.GetType().GetElementType() is { IsPrimitive: true } or { IsPointer: true } || array.Rank != 1)
                    continue;
                for (var i = 0; i < array.Length; i++)
                    Visit(array.GetValue(i), current, $"[{i}]");
                continue;
            }
            foreach (var field in Fields(current.GetType(), BindingFlags.Instance))
            {
                object? value;
                try
                {
                    value = field.GetValue(current);
                }
                catch (Exception)
                {
                    continue;
                }
                Visit(value, current, field.Name);
            }
        }
        return parents.Count >= Limit ? "The walk stopped at its limit before finding it." : "It isn't reachable from a static field (a thread, a GC handle or a pending finalizer holds it).";

        void Visit(object? value, object? parent, string via)
        {
            if (value is null or string or Pointer || value.GetType().IsPrimitive || value is MemberInfo or Assembly or Module)
                return;
            if (parents.TryAdd(value, (parent, via)))
                queue.Enqueue(value);
        }

        string Describe(object found)
        {
            var steps = new List<string>();
            for (object? at = found; at is not null && steps.Count < 60; at = parents[at].Parent)
                steps.Add($"{parents[at].Via} ({Name(at.GetType())}{Detail(at)})");
            steps.Reverse();
            return "Reachable from a static field:" + Environment.NewLine + string.Join(Environment.NewLine + "  → ", steps);
        }
    }

    /// <summary>For a timer, what it calls and when; that's what to look for in the code.</summary>
    private static string Detail(object value)
    {
        if (value.GetType().FullName != "System.Threading.TimerQueueTimer")
            return "";
        var callback = value.GetType().GetField("_timerCallback", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(value) as Delegate;
        var state = value.GetType().GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(value);
        var due = value.GetType().GetField("_dueTime", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(value);
        var period = value.GetType().GetField("_period", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(value);
        var stateText = state switch
        {
            null => "none",
            Delegate d => $"{d.Method.DeclaringType?.FullName}.{d.Method.Name}",
            // A Task.Delay: who awaits it (an async method's state machine names the method).
            Task t => $"{t.GetType().FullName} awaited by {typeof(Task).GetField("m_continuationObject", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(t)?.GetType().FullName}",
            _ => state.GetType().FullName,
        };
        return $": calls {callback?.Method.DeclaringType?.FullName}.{callback?.Method.Name}, state {stateText}, due {due} ms, period {period} ms";
    }

    private static string Name(Type type) => type.IsGenericType
        ? $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>"
        : type.Name;

    private static readonly Dictionary<(Type, BindingFlags), FieldInfo[]> FieldCache = [];

    private static FieldInfo[] Fields(Type type, BindingFlags kind)
    {
        if (FieldCache.TryGetValue((type, kind), out var known))
            return known;
        var fields = new List<FieldInfo>();
        for (var t = type; t is not null; t = kind == BindingFlags.Static ? null : t.BaseType)
            fields.AddRange(t.GetFields(kind | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(f => !f.FieldType.IsPointer && !f.FieldType.IsByRefLike && !f.FieldType.IsPrimitive && f.FieldType != typeof(string)));
        return FieldCache[(type, kind)] = [.. fields];
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }
}
