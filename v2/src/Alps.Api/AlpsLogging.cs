using System;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Alps.Api
{
    /// <summary>
    /// The library's logging, through Microsoft.Extensions.Logging (like the SLF4J logging of alps.java.api). By default
    /// nothing is logged (<see cref="NullLoggerFactory"/>). To see the library's messages, set a factory once at
    /// start-up:
    /// <code>
    /// AlpsLogging.LoggerFactory = LoggerFactory.Create(b => b.AddConsole().SetMinimumLevel(LogLevel.Debug));
    /// </code>
    /// What is logged: loading a document with load issues gives a warning with their number and the first one
    /// (category <c>Alps.Api.PassDocument</c>); validating gives a Debug message with the time taken and the number of
    /// findings, or that the previous report of the unchanged document was reused. SiSi (category
    /// <c>Alps.Api.Sisi.SiSi</c>) logs a summary of every run and the model check's validation step at Information, and
    /// each subject, each finding and the number of iterations at Debug, with the messages of the other libraries.
    /// </summary>
    public static class AlpsLogging
    {
        private static ILoggerFactory factory = NullLoggerFactory.Instance;

        /// <summary>
        /// The factory the library creates its loggers with; null restores the default (no logging). Loggers are
        /// looked up at every use, so a factory set later takes effect at once.
        /// </summary>
        public static ILoggerFactory LoggerFactory
        {
            get => factory;
            set => factory = value ?? NullLoggerFactory.Instance;
        }

        /// <summary>The logger of a category (a type's full name).</summary>
        internal static ILogger Logger(Type category) => factory.CreateLogger(category.FullName ?? category.Name);
    }
}
