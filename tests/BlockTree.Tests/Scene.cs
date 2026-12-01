using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BlockTree.Tests;

/// <summary>Helpers for building test documents and checking results.</summary>
internal static class Scene
{
    public static Brep Box(double x, double y = 0, double z = 0, double size = 1)
        => new Box(Plane.WorldXY, new Interval(x, x + size), new Interval(y, y + size), new Interval(z, z + size)).ToBrep();

    public static ObjectAttributes Named(string name, params int[] groups)
    {
        var a = new ObjectAttributes { Name = name };
        foreach (int g in groups) a.AddToGroup(g);
        return a;
    }

    public static DefinitionItem Item(GeometryBase geometry, string name, params int[] groups)
        => new(geometry, Named(name, groups));

    public static DefinitionItem Place(InstanceDefinition definition, Transform xform, string name)
        => new(new InstanceReferenceGeometry(definition.Id, xform), Named(name));

    public static InstanceDefinition Define(RhinoDoc doc, string name, params DefinitionItem[] items)
        => Definitions.Add(doc, name, "test", items);

    public static Guid Insert(RhinoDoc doc, InstanceDefinition definition, Transform xform, string name)
    {
        var id = doc.Objects.AddInstanceObject(definition.Index, xform, Named(name));
        Check.That(id != Guid.Empty, "could not place " + name);
        return id;
    }

    /// <summary>Carries a session mark at all, live session or not. For finding leftovers.</summary>
    public static bool Tagged(RhinoObject o) => !string.IsNullOrEmpty(o.Attributes.GetUserString(Sessions.TempKey));

    public static string[] Names(InstanceDefinition definition)
        => definition.GetObjects().Select(o => o.Attributes.Name ?? "").ToArray();

    /// <summary>Writes the document to a temporary file and opens it again headless.</summary>
    public static RhinoDoc Reopen(RhinoDoc doc)
    {
        var path = Path.Combine(Path.GetTempPath(), $"blocktree-test-{Guid.NewGuid():N}.3dm");
        Check.That(doc.WriteFile(path, new Rhino.FileIO.FileWriteOptions { SuppressDialogBoxes = true }),
            "could not write the test file");
        try { return RhinoDoc.OpenHeadless(path); }
        finally { File.Delete(path); }
    }
}

internal static class Check
{
    public static void That(bool condition, string message)
    {
        if (!condition) throw new TestFailure(message);
    }

    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new TestFailure($"{what}: expected {expected}, got {actual}");
    }

    public static void Throws<T>(Action action, string what) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new TestFailure(what + ": expected " + typeof(T).Name);
    }

    public static void Near(double expected, double actual, string what, double tolerance = 1e-9)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new TestFailure($"{what}: expected {expected}, got {actual}");
    }
}
