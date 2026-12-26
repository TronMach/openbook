using System.Reflection;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Two people doing one thing at the same moment, without leaving it to luck: the second one's work starts when a store
/// has answered the first one's question, and gets half a second to go through before the first one carries on. Work that
/// takes a turn waits for the first one's save; work that doesn't slips in between.
/// </summary>
internal static class AtTheSameTime
{
    /// <summary>
    /// The store, starting <paramref name="other"/> once, right after <paramref name="method"/> has answered.
    /// <paramref name="answer"/> is the second one's, there from the beginning: on a busy computer the first one can be
    /// done before the second one's work has given its task back.
    /// </summary>
    public static T After<T, TAnswer>(T store, string method, Func<Task<TAnswer>> other, out Task<TAnswer> answer) where T : class
    {
        var done = new TaskCompletionSource<TAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        answer = done.Task;
        var proxy = DispatchProxy.Create<T, Interrupted>();
        ((Interrupted)(object)proxy).Set(store, method, async started =>
        {
            started.Set();
            try
            {
                done.SetResult(await other());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return proxy;
    }

#pragma warning disable CA1852 // DispatchProxy makes its proxies from this class, so it can't be sealed.
    internal class Interrupted : DispatchProxy
#pragma warning restore CA1852
    {
        private object _store = null!;
        private string _method = "";
        private Func<ManualResetEventSlim, Task>? _other;

        public void Set(object store, string method, Func<ManualResetEventSlim, Task> other) => (_store, _method, _other) = (store, method, other);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var answer = targetMethod!.Invoke(_store, BindingFlags.DoNotWrapExceptions, null, args, null);
            if (targetMethod.Name == _method && Interlocked.Exchange(ref _other, null) is { } other)
            {
                ((Task)answer!).GetAwaiter().GetResult();
                // The half second counts from when the second one's work has a thread, however busy the computer is.
                var started = new ManualResetEventSlim();
                var second = Task.Run(() => other(started));
                started.Wait(TimeSpan.FromSeconds(30));
                Task.WaitAny(second, Task.Delay(500));
            }

            return answer;
        }
    }
}
