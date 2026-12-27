using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Alps.Api.Internal
{
    /// <summary>
    /// Runs recursive work on a thread with a stack that is large enough, whatever the caller's thread has: running out
    /// of stack would end the process.
    /// </summary>
    internal static class OwnThread
    {
        /// <summary>Runs a function on a thread with this stack size and returns its result (or throws its exception).</summary>
        public static T Run<T>(string name, int stackSize, Func<T> work)
        {
            T result = default!;
            ExceptionDispatchInfo? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    failure = ExceptionDispatchInfo.Capture(e);
                }
            }, stackSize)
            {
                Name = name,
                IsBackground = true,
            };
            thread.Start();
            thread.Join();
            failure?.Throw();
            return result;
        }
    }
}
