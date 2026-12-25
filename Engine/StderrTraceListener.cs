using System;
using System.Diagnostics;

namespace SEOffline
{
    /// <summary>Failed assertions on stderr instead of in a modal dialog. Plain trace output isn't repeated there: it may be a host's own.</summary>
    public sealed class StderrTraceListener : TraceListener
    {
        public override void Write(string message) { }

        public override void WriteLine(string message) { }

        public override void Fail(string message, string detailMessage)
        {
            Console.Error.WriteLine("[assert] " + message + (string.IsNullOrEmpty(detailMessage) ? "" : " - " + detailMessage));
            Console.Error.WriteLine(new StackTrace(2, false).ToString());
        }
    }
}
