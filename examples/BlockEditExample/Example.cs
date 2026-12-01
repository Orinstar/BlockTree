// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;
using BlockTree;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Input.Custom;
using Rhino.PlugIns;

// Give your own plugin its own id: never reuse this one.
[assembly: Guid("3f0a6c4e-8b1d-4c57-9a2e-6d5b1f4e7a90")]

namespace BlockEditExample;

public sealed class BlockEditExamplePlugIn : PlugIn
{
    public override PlugInLoadTime LoadTime => PlugInLoadTime.AtStartup;

    protected override LoadReturnCode OnLoad(ref string errorMessage)
    {
        // Repairs edits cut short by a crash or autosave, and saves open blocks with the file.
        Sessions.Attach();
        return LoadReturnCode.Success;
    }
}

/// <summary>Opens the picked block. Run it again on a block inside to go further in.</summary>
[CommandStyle(Style.ScriptRunner)]
public sealed class ExampleBlockOpen : Command
{
    public override string EnglishName => "ExampleBlockOpen";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        var get = new GetObject();
        get.SetCommandPrompt("Select a block to edit");
        get.GeometryFilter = ObjectType.InstanceReference;
        get.GroupSelect = false;
        get.SubObjectSelect = false;
        get.Get();
        if (get.CommandResult() != Result.Success) return get.CommandResult();
        var id = get.Object(0).ObjectId;
        doc.Objects.UnselectAll();
        try
        {
            var level = Sessions.OpenObject(doc, id, Outside.Lock, mode: OpenMode.Copy);
            RhinoApp.WriteLine($"Editing {level.Name}, used in {Sessions.CurrentOtherUses(doc)} other place(s).");
            return Result.Success;
        }
        catch (BlockClaimedException e)
        {
            // Another plugin owns this block: select it and let that plugin's command open it.
            doc.Objects.Select(id);
            RhinoApp.RunScript("_" + e.Claim.OpenCommand, false);
            return Result.Success;
        }
        catch (BlockTreeException e)
        {
            RhinoApp.WriteLine(e.Message);
            return Result.Failure;
        }
    }
}

/// <summary>Saves the current level into its block and closes it.</summary>
[CommandStyle(Style.DoNotRepeat)]
public sealed class ExampleBlockSave : Command
{
    public override string EnglishName => "ExampleBlockSave";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode) => Close.Level(doc, save: true);
}

/// <summary>Closes the current level, discarding its changes.</summary>
[CommandStyle(Style.DoNotRepeat)]
public sealed class ExampleBlockCancel : Command
{
    public override string EnglishName => "ExampleBlockCancel";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode) => Close.Level(doc, save: false);
}

internal static class Close
{
    public static Result Level(RhinoDoc doc, bool save)
    {
        if (!Sessions.IsOpen(doc))
        {
            RhinoApp.WriteLine("No block is being edited.");
            return Result.Nothing;
        }
        try
        {
            var result = save ? Sessions.Save(doc) : Sessions.Cancel(doc);
            RhinoApp.WriteLine(result.Saved ? $"Saved {result.Block}." : $"Closed {result.Block}.");
            return Result.Success;
        }
        catch (BlockTreeException e)
        {
            RhinoApp.WriteLine(e.Message);
            return Result.Failure;
        }
    }
}
