/*
 * Copyright 2026 Ho Tzin Mein
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using ChromaLab.Layers;

namespace ChromaLab.Services;

/// <summary>
/// Undo/redo stacks of <see cref="LayerDocument"/> snapshots with count and byte budgets.
/// </summary>
internal sealed class DocumentHistory
{
    /// <summary>Soft ceiling for combined undo+redo snapshot pixels (RGBA bytes).</summary>
    public const long MaxHistoryBytes = 1L * 1024 * 1024 * 1024;

    private readonly List<LayerDocument> _undo = [];
    private readonly List<LayerDocument> _redo = [];
    private long _undoBytes;
    private long _redoBytes;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _undoBytes = 0;
        _redoBytes = 0;
    }

    public void PushUndo(LayerDocument snapshot)
    {
        var bytes = snapshot.ApproximatePixelBytes();
        _undo.Add(snapshot);
        _undoBytes += bytes;
        ClearRedo();
        TrimUndo();
    }

    public LayerDocument? TryUndo(LayerDocument current)
    {
        if (_undo.Count == 0)
            return null;
        var restored = Pop(_undo, ref _undoBytes);
        var currentBytes = current.ApproximatePixelBytes();
        _redo.Add(current);
        _redoBytes += currentBytes;
        return restored;
    }

    public LayerDocument? TryRedo(LayerDocument current)
    {
        if (_redo.Count == 0)
            return null;
        var restored = Pop(_redo, ref _redoBytes);
        var currentBytes = current.ApproximatePixelBytes();
        _undo.Add(current);
        _undoBytes += currentBytes;
        TrimUndo();
        return restored;
    }

    private void ClearRedo()
    {
        _redo.Clear();
        _redoBytes = 0;
    }

    private void TrimUndo()
    {
        while (_undo.Count > ImageSession.MaxHistory)
            RemoveOldestUndo();

        // Keep at least one undo entry even if it alone exceeds the byte budget.
        while (
            _undo.Count > 1
            && _undoBytes + _redoBytes > MaxHistoryBytes
        )
            RemoveOldestUndo();
    }

    private void RemoveOldestUndo()
    {
        var oldest = _undo[0];
        _undoBytes -= oldest.ApproximatePixelBytes();
        if (_undoBytes < 0)
            _undoBytes = 0;
        _undo.RemoveAt(0);
    }

    private static LayerDocument Pop(List<LayerDocument> history, ref long bytes)
    {
        var last = history[^1];
        bytes -= last.ApproximatePixelBytes();
        if (bytes < 0)
            bytes = 0;
        history.RemoveAt(history.Count - 1);
        return last;
    }
}
