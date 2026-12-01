using System.Diagnostics;
using System.Reflection;
using System.Text;
using Rhino;

namespace BlockTree.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute;

public sealed class TestFailure(string message) : Exception(message);

/// <summary>Runs every [Test] method, each in a fresh headless document, and reports in plain text.</summary>
public static class Runner
{
    public static string RunAll(string? filter = null)
    {
        var report = new StringBuilder();
        report.AppendLine($"BlockTree tests in Rhino {RhinoApp.Version}");
        int passed = 0, failed = 0;
        var tests = typeof(Runner).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
            .Where(m => filter is null || (m.DeclaringType!.Name + "." + m.Name).Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.DeclaringType!.Name).ThenBy(m => m.MetadataToken);

        foreach (var test in tests)
        {
            var notes = new List<string>();
            var watch = Stopwatch.StartNew();
            using var doc = RhinoDoc.CreateHeadless(null);
            try
            {
                test.Invoke(null, [doc, (Action<string>)notes.Add]);
                passed++;
                report.AppendLine($"PASS {test.Name} ({watch.ElapsedMilliseconds} ms)");
            }
            catch (TargetInvocationException e)
            {
                failed++;
                var inner = e.InnerException ?? e;
                report.AppendLine($"FAIL {test.Name}: {inner.GetType().Name}: {inner.Message}");
                if (inner is not TestFailure && inner is not BlockTreeException)
                    report.AppendLine(inner.StackTrace);
            }
            foreach (var note in notes) report.AppendLine("     " + note);
        }
        // This copy of the library is thrown away after the run, so it must stop watching documents.
        Sessions.Detach();
        report.AppendLine($"{passed} passed, {failed} failed");
        return report.ToString();
    }
}
