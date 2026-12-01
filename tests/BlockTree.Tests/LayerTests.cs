using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// Blocks holding objects on layers that are off or locked, and parts the user hides or locks while
/// editing. No temporary copy may be left behind, and nothing may be lost from the block.
/// </summary>
public static class LayerTests
{
    private static RhinoObject[] All(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true }).ToArray();

    /// <summary>A block with one object on a layer that is off, one on a locked layer, and two ordinary ones.</summary>
    private static (Guid Root, int Off, int Locked) Build(RhinoDoc doc)
    {
        int off = doc.Layers.Add(new Layer { Name = "switched off" });
        int locked = doc.Layers.Add(new Layer { Name = "locked layer" });
        DefinitionItem On(int layer, double x, string name)
            => new(Box(x), new ObjectAttributes { Name = name, LayerIndex = layer });
        var room = Define(doc, "Room", On(off, 0, "off"), On(locked, 2, "held"), On(0, 4, "table"), On(0, 6, "chair"));
        var root = Insert(doc, room, Transform.Translation(0, 0, 10), "R");
        var l = doc.Layers[off];
        l.IsVisible = false;
        l = doc.Layers[locked];
        l.IsLocked = true;
        return (root, off, locked);
    }

    private static string Contents(RhinoDoc doc)
        => string.Join(" ", doc.InstanceDefinitions.Find("Room").GetObjects()
            .Select(o => $"{o.Attributes.Name}@{o.Geometry.GetBoundingBox(true).Min.Z:0.#}:{doc.Layers[o.Attributes.LayerIndex].Name}"));

    private static string Untouched(RhinoDoc doc)
        => $"off@0:switched off held@0:locked layer table@0:{doc.Layers[0].Name} chair@0:{doc.Layers[0].Name}";

    private static void OnlyTheBlockIsLeft(RhinoDoc doc, string when)
    {
        Check.Equal("R", string.Join(" ", All(doc).Select(o => o.Attributes.Name ?? "?").Order()), when + ": objects in the model");
        Check.Equal(0, All(doc).Count(Tagged), when + ": temporary objects left");
        Check.Equal("Normal", All(doc).Single().Attributes.Mode.ToString(), when + ": block");
    }

    [Test]
    public static void NothingIsLeftFromLayersThatAreOffOrLocked(RhinoDoc doc, Action<string> note)
    {
        foreach (var mode in new[] { OpenMode.Copy, OpenMode.Lazy })
        foreach (var save in new[] { true, false })
        {
            using var d = RhinoDoc.CreateHeadless(null);
            var (root, _, _) = Build(d);
            for (int round = 1; round <= 2; round++)
            {
                Sessions.OpenObject(d, root, mode: mode);
                if (mode == OpenMode.Lazy) Sessions.ExtractAll(d);
                var result = save ? Sessions.Save(d) : Sessions.Cancel(d);
                var when = $"{mode}, {(save ? "save" : "cancel")}, round {round}";
                Check.That(!result.Saved, when + ": nothing changed, so nothing written");
                OnlyTheBlockIsLeft(d, when);
                Check.Equal(Untouched(d), Contents(d), when + ": block contents");
            }
        }
    }

    [Test]
    public static void PartsHiddenOrLockedWhileEditingAreSavedAndNotLeftBehind(RhinoDoc doc, Action<string> note)
    {
        foreach (var save in new[] { true, false })
        {
            using var d = RhinoDoc.CreateHeadless(null);
            var (root, _, _) = Build(d);
            Sessions.OpenObject(d, root, mode: OpenMode.Copy);
            RhinoObject Part(string name) => All(d).Single(o => o.Attributes.Name == name && Sessions.IsTemporary(o));
            Guid table = Part("table").Id, chair = Part("chair").Id;
            d.Objects.Transform(table, Transform.Translation(0, 0, 1), true);
            d.Objects.Transform(chair, Transform.Translation(0, 0, 2), true);
            d.Objects.Hide(table, true);
            d.Objects.Lock(chair, true);
            if (save) Sessions.Save(d); else Sessions.Cancel(d);
            var when = save ? "save" : "cancel";
            OnlyTheBlockIsLeft(d, when);
            var expected = save
                ? $"off@0:switched off held@0:locked layer table@1:{d.Layers[0].Name} chair@2:{d.Layers[0].Name}"
                : Untouched(d);
            Check.Equal(expected, Contents(d), when + ": block contents");
        }
    }

    [Test]
    public static void ASessionOnOffAndLockedLayersIsRecoveredCleanly(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        using var reopened = Reopen(doc);
        Sessions.Cancel(doc);
        Sessions.Recover(reopened);
        OnlyTheBlockIsLeft(reopened, "recovered");
        Check.Equal(Untouched(reopened), Contents(reopened), "block contents");
    }
}
