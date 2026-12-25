using System.Reflection;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Two people doing one thing at the same moment, without leaving it to luck: the second one's work starts when a store
/// has answered the first one's question, and gets half a second to go through before the first one carries on. Work that
/// takes a turn waits for the first one's save; work that doesn't slips in between.
/// </summary>
internal static class AtTheSameTime
{
    /// <summary>The store, starting <paramref name="other"/> once, right after <paramref name="method"/> has answered.</summary>
    public static T After<T>(T store, string method, Func<Task> other) where T : class
    {
        var proxy = DispatchProxy.Create<T, Interrupted>();
        ((Interrupted)(object)proxy).Set(store, method, other);
        return proxy;
    }

#pragma warning disable CA1852 // DispatchProxy makes its proxies from this class, so it can't be sealed.
    internal class Interrupted : DispatchProxy
#pragma warning restore CA1852
    {
        private object _store = null!;
        private string _method = "";
        private Func<Task>? _other;

        public void Set(object store, string method, Func<Task> other) => (_store, _method, _other) = (store, method, other);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var answer = targetMethod!.Invoke(_store, BindingFlags.DoNotWrapExceptions, null, args, null);
            if (targetMethod.Name == _method && Interlocked.Exchange(ref _other, null) is { } other)
            {
                ((Task)answer!).GetAwaiter().GetResult();
                Task.WaitAny(Task.Run(other), Task.Delay(500));
            }

            return answer;
        }
    }
}
