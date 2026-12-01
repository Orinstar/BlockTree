// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino;

namespace BlockTree;

/// <summary>
/// Groups one BlockTree operation into one undo step when no command is already recording,
/// for example when a script calls the library. Inside a command, the command's own step is used.
/// </summary>
internal readonly struct UndoScope : IDisposable
{
    private readonly RhinoDoc? _doc;
    private readonly uint _serial;

    private UndoScope(RhinoDoc doc, uint serial)
    {
        _doc = doc;
        _serial = serial;
    }

    public static UndoScope Begin(RhinoDoc doc, string label)
        => doc.UndoRecordingEnabled && !doc.UndoRecordingIsActive
            ? new UndoScope(doc, doc.BeginUndoRecord("BlockTree: " + label))
            : default;

    public void Dispose()
    {
        if (_doc is not null && _serial != 0) _doc.EndUndoRecord(_serial);
    }
}
