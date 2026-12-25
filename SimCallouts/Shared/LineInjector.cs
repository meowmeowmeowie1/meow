#nullable disable
using System;
using System.Reflection;

namespace SimCallouts
{
    // Hands one network log line to OverlayPlugin's own log listener, which passes it on to the
    // overlays (cactbot). Only that listener is called: the parser never sees the line and nothing is
    // written to the log file, so simulated pulls stay out of logs and uploads.
    //
    // The same types exist in ACT and in IINACT's stand-in for it, so this one file serves both. It
    // goes through reflection because neither is available to build against.
    public sealed class LineInjector
    {
        private const string ActAssembly = "Advanced Combat Tracker";
        private const string ListenerType = "FFXIVOptionalEventSource";
        private const BindingFlags AnyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        private Delegate listener;
        private ConstructorInfo newArgs;
        private DateTime lookAgainAt = DateTime.MinValue;

        public bool Connected { get { return listener != null; } }

        // Empty while connected or when ACT/IINACT simply isn't there.
        public string LastError { get; private set; }

        public LineInjector()
        {
            LastError = "";
        }

        public bool Deliver(string line)
        {
            Refresh();
            if (listener == null) return false;
            try
            {
                listener.DynamicInvoke(false, CreateArgs(line));
                return true;
            }
            catch (Exception e)
            {
                LastError = (e.InnerException ?? e).Message;
                Forget();
                return false;
            }
        }

        // The listener goes stale when ACT or IINACT reloads its plugins.
        public void Refresh()
        {
            if (DateTime.UtcNow < lookAgainAt) return;
            lookAgainAt = DateTime.UtcNow.AddSeconds(3);
            listener = null;
            newArgs = null;
            try
            {
                // The last match is the newest copy.
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    if (assembly.GetName().Name == ActAssembly)
                        Find(assembly);
                if (listener != null) LastError = "";
            }
            catch (Exception e)
            {
                LastError = e.Message;
            }
        }

        public void Forget()
        {
            listener = null;
            newArgs = null;
            lookAgainAt = DateTime.MinValue;
        }

        private void Find(Assembly act)
        {
            var globals = act.GetType("Advanced_Combat_Tracker.ActGlobals");
            if (globals == null) return;
            object form = null;
            var formField = globals.GetField("oFormActMain", AnyMember);
            if (formField != null) form = formField.GetValue(null);
            else
            {
                var formProperty = globals.GetProperty("oFormActMain", AnyMember);
                if (formProperty != null) form = formProperty.GetValue(null, null);
            }
            if (form == null) return;

            FieldInfo eventField = null;
            for (var type = form.GetType(); type != null && eventField == null; type = type.BaseType)
                eventField = type.GetField("BeforeLogLineRead", AnyMember | BindingFlags.DeclaredOnly);
            var handlers = eventField == null ? null : eventField.GetValue(form) as Delegate;
            if (handlers == null) return;

            foreach (var handler in handlers.GetInvocationList())
            {
                if (handler.Method.DeclaringType == null || handler.Method.DeclaringType.Name != ListenerType) continue;
                var parameters = handler.Method.GetParameters();
                if (parameters.Length != 2) continue;
                foreach (var constructor in parameters[1].ParameterType.GetConstructors())
                {
                    if (constructor.GetParameters().Length < 5) continue;
                    newArgs = constructor;
                    listener = handler;
                    break;
                }
            }
        }

        // (line, type, time, zone, inCombat[, log name]) in both.
        private object CreateArgs(string line)
        {
            var parameters = newArgs.GetParameters();
            var values = new object[parameters.Length];
            var lineGiven = false;
            for (var i = 0; i < parameters.Length; i++)
            {
                var type = parameters[i].ParameterType;
                if (type == typeof(string))
                {
                    values[i] = lineGiven ? "" : line;
                    lineGiven = true;
                }
                else if (type == typeof(int)) values[i] = TypeOf(line);
                else if (type == typeof(DateTime)) values[i] = DateTime.Now;
                else if (type == typeof(bool)) values[i] = false;
            }
            return newArgs.Invoke(values);
        }

        public static int TypeOf(string line)
        {
            var end = line.IndexOf('|');
            int type;
            return end > 0 && int.TryParse(line.Substring(0, end), out type) ? type : -1;
        }
    }
}
