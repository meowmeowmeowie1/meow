using System;
using System.Collections.Generic;

namespace Advanced_Combat_Tracker
{
    public delegate void LogLineEventDelegate(bool isImport, LogLineEventArgs logInfo);

    // Both constructors, in the shape ACT has them.
    public class LogLineEventArgs : EventArgs
    {
        public readonly string originalLogLine;
        public string logLine;
        public int detectedType;

        public LogLineEventArgs(string LogLine, int DetectedType, DateTime DetectedTime, string DetectedZone, bool InCombat)
            : this(LogLine, DetectedType, DetectedTime, DetectedZone, InCombat, "") { }

        public LogLineEventArgs(string LogLine, int DetectedType, DateTime DetectedTime, string DetectedZone, bool InCombat, string CompanionLogName)
        {
            originalLogLine = LogLine;
            logLine = LogLine;
            detectedType = DetectedType;
        }
    }

    public class FormBase { }

    public class FormActMain : FormBase
    {
        public event LogLineEventDelegate BeforeLogLineRead;
        public bool HasListeners { get { return BeforeLogLineRead != null; } }
    }

    public static class ActGlobals
    {
        public static FormActMain oFormActMain = new FormActMain();
    }
}

// OverlayPlugin's listener, by its real name; it keeps lines as cactbot would get them.
public class FFXIVOptionalEventSource
{
    public readonly List<string> Lines = new List<string>();
    public readonly List<int> Types = new List<int>();

    public FFXIVOptionalEventSource()
    {
        Advanced_Combat_Tracker.ActGlobals.oFormActMain.BeforeLogLineRead += LogLineHandler;
    }

    private void LogLineHandler(bool isImport, Advanced_Combat_Tracker.LogLineEventArgs args)
    {
        if (isImport) return;
        lock (Lines)
        {
            Lines.Add(args.originalLogLine);
            Types.Add(args.detectedType);
        }
    }
}

// The combat parser, which must not get simulated lines.
public class CombatParser
{
    public int Seen;

    public CombatParser()
    {
        Advanced_Combat_Tracker.ActGlobals.oFormActMain.BeforeLogLineRead += (_, __) => Seen++;
    }
}
