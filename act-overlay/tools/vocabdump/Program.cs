using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections;
using System.Text.Json;

var dll = args[0];
var depDirs = args.Skip(1).ToArray();
AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
{
    var name = new AssemblyName(e.Name).Name + ".dll";
    foreach (var d in depDirs.Prepend(Path.GetDirectoryName(dll)!))
    {
        var p = Path.Combine(d, name);
        if (File.Exists(p)) return Assembly.LoadFrom(p);
    }
    return null;
};
var asm = Assembly.LoadFrom(dll);
var t = asm.GetType("WrathCombo.Combos.PvE.Content.MitigationPlans")!;
object Get(string f) => t.GetField(f, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
var vocab = (IDictionary)Get("Vocabulary");
var eu = ((IEnumerable)Get("EukrasianNames")).Cast<string>().ToArray();
var follow = ((IEnumerable)Get("FollowUps")).Cast<uint>().ToArray();
var maxLead = (IDictionary)Get("MaxLead");
var outObj = new {
    vocabulary = vocab.Keys.Cast<string>().ToDictionary(k => k, k => (uint)vocab[k]!),
    eukrasian = eu,
    followUps = follow,
    maxLead = maxLead.Keys.Cast<uint>().ToDictionary(k => k.ToString(), k => (float)maxLead[k]!),
};
Console.WriteLine(JsonSerializer.Serialize(outObj, new JsonSerializerOptions { WriteIndented = false }));
