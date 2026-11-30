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

using System.Numerics;
using Avalonia.Media.Imaging;
using ChromaFx.Core;
using ChromaFx.Core.Colors;
using ChromaFx.IO.Encoders;
using ChromaFx.Processing;
using ChromaFx.Processing.Filters.Drawing;
using ChromaFx.Processing.Numerics;
using ChromaLab.Filters;
using ChromaLab.Layers;
using ChromaLab.Macros;
using ChromaLab.Services.Ora;
using Rectangle = ChromaFx.Processing.Numerics.Rectangle;

namespace ChromaLab.Services;

/// <summary>
/// Holds the working <see cref="LayerDocument"/>, composite cache, undo/redo, and preview bitmap.
/// Filters mutate the active layer; display is the flattened composite.
/// </summary>
public sealed class ImageSession : IDisposable
{
    /// <summary>
    /// Maximum undo (and redo) depth. Older snapshots are dropped.
    /// </summary>
    public const int MaxHistory = 24;

    private readonly DocumentHistory _history = new();
    private LayerDocument? _original;
    private Image? _originalComposite;
    private LayerDocument? _document;
    private Image? _composite;
    private Image? _previewScratch;
    private WriteableBitmap? _preview;
    private int _previewGeneration;
    private int _previewInFlight;
    private bool _comparing;
    private Animation? _animation;
    private bool _showingAnimationFrame;
    private bool _layerMoving;
    private int _layerMoveOriginX;
    private int _layerMoveOriginY;
    private LayerDocument? _paintUndo;
    private int _paintLastX;
    private int _paintLastY;
    private bool _paintDrew;
    private int _paintDirtyY0 = int.MaxValue;
    private int _paintDirtyY1 = -1;
    private long _lastDisplayTimestamp;

    /// <summary>
    /// Raised after the working document or preview changes.
    /// </summary>
    public event EventHandler<SessionChangeKind>? Changed;

    public bool HasImage => _document is not null;
    public LayerDocument? Document => _document;
    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public bool IsPreviewing { get; private set; }
    public bool IsDirty { get; private set; }
    public string? Path { get; private set; }

    public string SizeLabel =>
        _document is null ? "No image" : $"{_document.Width}×{_document.Height}";

    public string LayerLabel => _document?.LayerStatusLabel ?? "";

    public string DisplayName =>
        Path is null ? "Untitled" : System.IO.Path.GetFileName(Path);

    public WriteableBitmap? Preview => _preview;
    public bool HasAnimation => _animation is { Count: > 1 };
    public int AnimationFrameCount => _animation?.Count ?? 0;
    public bool IsShowingAnimationFrame => _showingAnimationFrame;
    public bool IsComparing => _comparing;
    public ushort AnimationRepeatCount => _animation?.RepeatCount ?? 0;

    /// <summary>
    /// Loads off the UI thread, then swaps state on the caller context.
    /// </summary>
    public async Task OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        var (doc, anim) = await Task.Run(() => DocumentStorage.Load(path), cancellationToken)
            .ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        Replace(doc, path, clearHistory: true, dirty: false, anim);
    }

    /// <summary>
    /// Saves off the UI thread, then updates path and clears dirty on the caller context.
    /// </summary>
    public async Task SaveAsync(
        string path,
        IImageEncoder? encoder = null,
        CancellationToken cancellationToken = default
    )
    {
        if (_document is null || _composite is null)
            throw new InvalidOperationException("No image loaded.");

        var ora = OraCodec.IsOraPath(path);
        LayerDocument? docSnap = ora ? _document.Clone() : null;
        Image? compositeSnap = ora ? null : _composite.Clone();
        var animSnap = !ora ? TrySnapshotAnimationExport(compositeSnap!) : null;

        await Task.Run(
                () =>
                {
                    if (ora)
                        DocumentStorage.Write(docSnap!, null, path, encoder);
                    else if (animSnap is not null && encoder is IAnimationEncoder animEncoder)
                        DocumentStorage.WriteAnimation(animSnap, path, animEncoder);
                    else
                        DocumentStorage.WriteFile(compositeSnap!, path, encoder);
                },
                cancellationToken
            )
            .ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        Path = path;
        IsDirty = false;
        RaiseChanged(SessionChangeKind.Full);
    }

    /// <summary>
    /// Writes a flattened copy with the given encoder. Does not change <see cref="Path"/> or dirty.
    /// </summary>
    public async Task ExportAsync(
        string path,
        IImageEncoder encoder,
        CancellationToken cancellationToken = default
    )
    {
        if (_composite is null)
            throw new InvalidOperationException("No image loaded.");

        ArgumentNullException.ThrowIfNull(encoder);
        var snapshot = _composite.Clone();
        var animSnap = TrySnapshotAnimationExport(snapshot);
        await Task.Run(
                () =>
                {
                    if (animSnap is not null && encoder is IAnimationEncoder animEncoder)
                        DocumentStorage.WriteAnimation(animSnap, path, animEncoder);
                    else
                        DocumentStorage.WriteFile(snapshot, path, encoder);
                },
                cancellationToken
            )
            .ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// When a multi-frame animation is attached and <paramref name="frame0"/> matches its size,
    /// returns a copy with frame 0 replaced by the composite (edits apply to the first frame).
    /// </summary>
    private Animation? TrySnapshotAnimationExport(Image frame0)
    {
        if (_animation is not { Count: > 1 })
            return null;
        if (frame0.Width != _animation[0].Width || frame0.Height != _animation[0].Height)
            return null;

        var copy = new Animation(_animation);
        copy[0] = frame0;
        return copy;
    }

    /// <summary>
    /// Restores the document as opened. Pushes the current state onto undo (so Reset itself is undoable).
    /// </summary>
    public void Reset()
    {
        if (_original is null || _document is null)
            return;

        EndPreview();
        _history.PushUndo(_document);
        _document = _original.Clone();
        IsDirty = false;
        CommitDisplay(SessionChangeKind.Full);
    }

    /// <summary>
    /// Maps a document-space rectangle onto the active layer's pixel bounds, or null if empty.
    /// </summary>
    public Rectangle? MapDocumentRectToActiveLayer(int docX, int docY, int width, int height)
    {
        if (_document is null || width < 1 || height < 1)
            return null;

        var layer = _document.ActiveLayer;
        var localX = docX - layer.X;
        var localY = docY - layer.Y;
        var layerW = layer.Pixels.Width;
        var layerH = layer.Pixels.Height;

        var x0 = Math.Clamp(localX, 0, layerW);
        var y0 = Math.Clamp(localY, 0, layerH);
        var x1 = Math.Clamp(localX + width, 0, layerW);
        var y1 = Math.Clamp(localY + height, 0, layerH);
        var w = x1 - x0;
        var h = y1 - y0;
        if (w < 1 || h < 1)
            return null;

        return new Rectangle(x0, y0, w, h);
    }

    /// <summary>
    /// Clones the document, mutates the active layer on a worker, then commits undo + preview.
    /// </summary>
    public Task MutateAsync(
        Action<IImageProcessingContext> action,
        CancellationToken cancellationToken = default
    ) => MutateAsync(action, targetLocation: null, cancellationToken);

    /// <summary>
    /// Like <see cref="MutateAsync(Action{IImageProcessingContext}, CancellationToken)"/> but
    /// limits filters to a layer-local region (<c>Image.Mutate(op, region)</c>).
    /// </summary>
    public async Task MutateAsync(
        Action<IImageProcessingContext> action,
        Rectangle? targetLocation,
        CancellationToken cancellationToken = default
    )
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");

        EndPreview();
        // Keep current document as undo; only clone the working copy.
        var undoSnapshot = _document;
        var work = _document.Clone();
        var region = targetLocation ?? default;

        await Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    work.ActiveLayer.Pixels.Mutate(action, region);
                    LabDecodeLimits.Interactive.EnsureDimensions(
                        work.ActiveLayer.Pixels.Width,
                        work.ActiveLayer.Pixels.Height,
                        "Filter"
                    );
                },
                cancellationToken
            )
            .ConfigureAwait(true);

        cancellationToken.ThrowIfCancellationRequested();
        _history.PushUndo(undoSnapshot);
        _document = work;
        if (
            _composite is null
            || !LayerCompositor.CompositeInto(work, _composite)
        )
            _composite = work.Composite();
        IsDirty = true;
        RefreshPreview();
        RaiseChanged(SessionChangeKind.Full);
    }

    /// <summary>
    /// Throws when applying <paramref name="filterId"/> would exceed interactive size limits.
    /// Skip when a region is set (growth filters ignore partial regions or stay same-size).
    /// </summary>
    public void EnsureFilterGrowthFits(
        string filterId,
        FilterValues values,
        Rectangle? targetLocation = null
    )
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");
        if (targetLocation is not null)
            return;

        var parms = values
            .ToDictionary()
            .ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal);
        var layer = _document.ActiveLayer.Pixels;
        if (
            !FilterGrowth.TryEstimateOutputSize(
                filterId,
                parms,
                layer.Width,
                layer.Height,
                out var w,
                out var h
            )
        )
            throw new InvalidOperationException("Filter would exceed image size limits.");

        if (w == layer.Width && h == layer.Height)
            return;

        LabDecodeLimits.Interactive.EnsureDimensions(w, h, "Filter");
    }

    /// <summary>
    /// Runs <paramref name="action"/> on a clone of the active layer and updates only the
    /// display bitmap (full composite with that preview layer). Does not touch undo/redo or dirty.
    /// </summary>
    public Task PreviewAsync(
        Action<IImageProcessingContext> action,
        CancellationToken cancellationToken = default
    ) => PreviewAsync(action, targetLocation: null, cancellationToken);

    /// <summary>
    /// Like <see cref="PreviewAsync(Action{IImageProcessingContext}, CancellationToken)"/> with
    /// an optional layer-local filter region.
    /// </summary>
    public async Task PreviewAsync(
        Action<IImageProcessingContext> action,
        Rectangle? targetLocation,
        CancellationToken cancellationToken = default
    )
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");

        // Coalesce: only one preview mutation in flight; newer requests supersede via generation.
        var generation = Interlocked.Increment(ref _previewGeneration);
        while (Interlocked.CompareExchange(ref _previewInFlight, 1, 0) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            if (generation != _previewGeneration)
                return;
        }

        try
        {
            if (generation != _previewGeneration)
                return;

            var work = _document.CloneForActivePreview();
            var region = targetLocation ?? default;
            var scratch = EnsurePreviewScratch(work.Width, work.Height);
            await Task.Run(
                    () =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        work.ActiveLayer.Pixels.Mutate(action, region);
                        LabDecodeLimits.Interactive.EnsureDimensions(
                            work.ActiveLayer.Pixels.Width,
                            work.ActiveLayer.Pixels.Height,
                            "Filter"
                        );
                        cancellationToken.ThrowIfCancellationRequested();
                        // Growth filters may change canvas size; fall back to a fresh composite.
                        if (
                            work.Width != scratch.Width
                            || work.Height != scratch.Height
                            || !LayerCompositor.CompositeInto(work, scratch)
                        )
                        {
                            scratch = work.Composite();
                        }
                    },
                    cancellationToken
                )
                .ConfigureAwait(true);

            cancellationToken.ThrowIfCancellationRequested();
            if (generation != _previewGeneration)
                return;

            if (
                scratch.Width != work.Width
                || scratch.Height != work.Height
            )
            {
                // Mutate grew the document; keep scratch for next same-size preview only.
                _previewScratch = null;
            }

            _preview = AvaloniaImageBridge.UpdateOrCreate(_preview, scratch);
            IsPreviewing = true;
            RaiseChanged(SessionChangeKind.PreviewOnly);
        }
        finally
        {
            Interlocked.Exchange(ref _previewInFlight, 0);
        }
    }

    /// <summary>
    /// Drops a live preview and shows the committed composite again.
    /// </summary>
    public void ClearPreview()
    {
        var wasPreviewing = IsPreviewing;
        EndPreview();
        if (!wasPreviewing)
            return;

        RefreshPreview();
        RaiseChanged(SessionChangeKind.PreviewOnly);
    }

    public bool Undo()
    {
        if (_document is null)
            return false;

        EndPreview();
        var previous = _history.TryUndo(_document);
        if (previous is null)
            return false;

        _document = previous;
        IsDirty = true;
        CommitDisplay(SessionChangeKind.Full);
        return true;
    }

    public bool Redo()
    {
        if (_document is null)
            return false;

        EndPreview();
        var next = _history.TryRedo(_document);
        if (next is null)
            return false;

        _document = next;
        IsDirty = true;
        CommitDisplay(SessionChangeKind.Full);
        return true;
    }

    /// <summary>
    /// Pushes undo, runs <paramref name="edit"/> on the document, recomposites.
    /// </summary>
    public void EditDocument(Action<LayerDocument> edit)
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");

        ArgumentNullException.ThrowIfNull(edit);
        CancelActiveLayerMove(commit: false);
        CancelPaintStroke(commit: false);
        EndPreview();
        _history.PushUndo(_document.Clone());
        edit(_document);
        IsDirty = true;
        CommitDisplay(SessionChangeKind.Full);
    }

    /// <summary>True while a Move-tool drag is in progress.</summary>
    public bool IsMovingActiveLayer => _layerMoving;

    /// <summary>
    /// Starts dragging the active layer offset. Undo is recorded on
    /// <see cref="EndActiveLayerMove"/> if the offset changed.
    /// </summary>
    public void BeginActiveLayerMove()
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");
        if (_layerMoving)
            return;

        EndPreview();
        _layerMoving = true;
        _layerMoveOriginX = _document.ActiveLayer.X;
        _layerMoveOriginY = _document.ActiveLayer.Y;
    }

    /// <summary>
    /// Sets active-layer offset to origin + document-space delta (live, no undo yet).
    /// </summary>
    public void UpdateActiveLayerMove(int deltaX, int deltaY)
    {
        if (_document is null || !_layerMoving)
            return;

        _document.ActiveLayer.X = _layerMoveOriginX + deltaX;
        _document.ActiveLayer.Y = _layerMoveOriginY + deltaY;
        RequestPreviewRefresh();
    }

    /// <summary>
    /// Commits the move (one undo) or discards if the offset did not change.
    /// </summary>
    public bool EndActiveLayerMove()
    {
        if (_document is null || !_layerMoving)
            return false;

        var changed =
            _document.ActiveLayer.X != _layerMoveOriginX
            || _document.ActiveLayer.Y != _layerMoveOriginY;
        if (changed)
        {
            // Snapshot previous offsets without cloning at begin (cheap cancelled moves).
            var snap = _document.Clone();
            snap.ActiveLayer.X = _layerMoveOriginX;
            snap.ActiveLayer.Y = _layerMoveOriginY;
            _history.PushUndo(snap);
            IsDirty = true;
        }

        _layerMoving = false;
        FlushPreviewRefresh();
        RaiseChanged(SessionChangeKind.Full);
        return changed;
    }

    /// <summary>
    /// Cancels an in-progress move. When <paramref name="commit"/> is false, restores origin.
    /// </summary>
    public void CancelActiveLayerMove(bool commit = false)
    {
        if (!_layerMoving || _document is null)
            return;

        if (commit)
        {
            EndActiveLayerMove();
            return;
        }

        _document.ActiveLayer.X = _layerMoveOriginX;
        _document.ActiveLayer.Y = _layerMoveOriginY;
        _layerMoving = false;
        CommitDisplay(SessionChangeKind.Full);
    }

    /// <summary>Nudge active layer by pixels (one undo step).</summary>
    public void NudgeActiveLayer(int deltaX, int deltaY)
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");
        if (deltaX == 0 && deltaY == 0)
            return;

        EditDocument(d =>
        {
            d.ActiveLayer.X += deltaX;
            d.ActiveLayer.Y += deltaY;
        });
    }

    /// <summary>True while a pencil stroke is in progress.</summary>
    public bool IsPainting => _paintUndo is not null;

    /// <summary>
    /// Maps document coordinates onto the active layer, or false if outside the layer.
    /// </summary>
    public bool TryMapDocumentToActiveLayer(int docX, int docY, out int layerX, out int layerY)
    {
        layerX = 0;
        layerY = 0;
        if (_document is null)
            return false;

        var layer = _document.ActiveLayer;
        layerX = docX - layer.X;
        layerY = docY - layer.Y;
        return layerX >= 0
            && layerY >= 0
            && layerX < layer.Pixels.Width
            && layerY < layer.Pixels.Height;
    }

    /// <summary>Samples the current composite at document coordinates.</summary>
    public bool TrySampleComposite(int docX, int docY, out Color color)
    {
        color = default;
        if (_composite is null)
            return false;
        if (docX < 0 || docY < 0 || docX >= _composite.Width || docY >= _composite.Height)
            return false;
        color = _composite.GetRowSpan(docY)[docX];
        return true;
    }

    /// <summary>
    /// Flood-fills the active layer at a document-space seed (optional filter region).
    /// </summary>
    public bool FloodFillActiveLayer(
        Color color,
        int docX,
        int docY,
        Rectangle? targetLocation = null
    )
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");
        if (!TryMapDocumentToActiveLayer(docX, docY, out var lx, out var ly))
            return false;

        EditDocument(d =>
        {
            var region = targetLocation ?? default;
            d.ActiveLayer.Pixels.Mutate(ctx => ctx.FloodFill(color, lx, ly), region);
        });
        return true;
    }

    /// <summary>Starts a pencil stroke at a document-space point.</summary>
    public bool BeginPaintStroke(Color color, int docX, int docY, int strokeWidth = 1)
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");
        if (_paintUndo is not null)
            return false;
        if (!TryMapDocumentToActiveLayer(docX, docY, out var lx, out var ly))
            return false;

        CancelActiveLayerMove(commit: false);
        EndPreview();
        // Keep current document as undo; paint on a working clone.
        _paintUndo = _document;
        _document = _document.Clone();
        _paintLastX = lx;
        _paintLastY = ly;
        ClearPaintDirty();
        var width = Math.Max(1, strokeWidth);
        _document.ActiveLayer.Pixels.Mutate(ctx =>
            ctx.DrawRectangle(color, filled: true, new Rectangle(lx, ly, width, width))
        );
        _paintDrew = true;
        ExpandPaintDirty(ly, ly + width);
        RequestPreviewRefresh();
        return true;
    }

    /// <summary>Extends the pencil stroke to a document-space point.</summary>
    public void AppendPaintStroke(Color color, int docX, int docY, int strokeWidth = 1)
    {
        if (_document is null || _paintUndo is null)
            return;
        if (!TryMapDocumentToActiveLayer(docX, docY, out var lx, out var ly))
            return;

        var width = Math.Max(1, strokeWidth);
        if (lx == _paintLastX && ly == _paintLastY && _paintDrew)
            return;

        _document.ActiveLayer.Pixels.Mutate(ctx =>
            ctx.Apply(
                new Polyline(color, new Vector2(_paintLastX, _paintLastY), new Vector2(lx, ly))
                {
                    StrokeWidth = width,
                }
            )
        );
        var pad = width;
        ExpandPaintDirty(
            Math.Min(_paintLastY, ly) - pad,
            Math.Max(_paintLastY, ly) + pad + 1
        );
        _paintLastX = lx;
        _paintLastY = ly;
        _paintDrew = true;
        RequestPreviewRefresh();
    }

    /// <summary>Commits the pencil stroke (one undo) if any paint was applied.</summary>
    public bool EndPaintStroke()
    {
        if (_document is null || _paintUndo is null)
            return false;

        var changed = _paintDrew;
        if (changed)
        {
            _history.PushUndo(_paintUndo);
            IsDirty = true;
            FlushPreviewRefresh();
        }
        else
        {
            // No paint applied — restore the pre-stroke document.
            _document = _paintUndo;
            RebuildComposite();
            RefreshPreview();
        }

        _paintUndo = null;
        _paintDrew = false;
        ClearPaintDirty();
        RaiseChanged(SessionChangeKind.Full);
        return changed;
    }

    /// <summary>Cancels an in-progress pencil stroke.</summary>
    public void CancelPaintStroke(bool commit = false)
    {
        if (_paintUndo is null || _document is null)
            return;

        if (commit)
        {
            EndPaintStroke();
            return;
        }

        _document = _paintUndo;
        _paintUndo = null;
        _paintDrew = false;
        ClearPaintDirty();
        CommitDisplay(SessionChangeKind.Full);
    }

    /// <summary>
    /// Runs a filter macro on the active layer as a single undo step.
    /// </summary>
    public async Task ApplyMacroAsync(
        MacroDefinition macro,
        CancellationToken cancellationToken = default
    )
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");

        ArgumentNullException.ThrowIfNull(macro);
        MacroRunner.ValidateOrThrow(macro);

        EndPreview();
        var undoSnapshot = _document;
        var work = _document.Clone();

        await Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    MacroRunner.Apply(work.ActiveLayer.Pixels, macro, cancellationToken);
                },
                cancellationToken
            )
            .ConfigureAwait(true);

        cancellationToken.ThrowIfCancellationRequested();
        _history.PushUndo(undoSnapshot);
        _document = work;
        if (
            _composite is null
            || !LayerCompositor.CompositeInto(work, _composite)
        )
            _composite = work.Composite();
        IsDirty = true;
        RefreshPreview();
        RaiseChanged(SessionChangeKind.Full);
    }

    /// <summary>
    /// Changes the document canvas size (one undo step). Layer pixels/offsets unchanged.
    /// </summary>
    public void ResizeCanvas(int width, int height)
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "Canvas size must be at least 1×1.");
        LabDecodeLimits.Interactive.EnsureDimensions(width, height, "Canvas");
        if (_document.Width == width && _document.Height == height)
            return;

        EndPreview();
        _history.PushUndo(_document.Clone());
        _document.SetCanvasSize(width, height);
        IsDirty = true;
        CommitDisplay(SessionChangeKind.Full);
    }

    /// <summary>
    /// Crops the active layer to a document-space rectangle (one undo step).
    /// </summary>
    public (int Width, int Height)? CropActiveLayer(int docX, int docY, int width, int height)
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");
        if (width < 1 || height < 1)
            return null;

        var layer = _document.ActiveLayer;
        var localX = docX - layer.X;
        var localY = docY - layer.Y;
        var layerW = layer.Pixels.Width;
        var layerH = layer.Pixels.Height;

        var x0 = Math.Clamp(localX, 0, layerW);
        var y0 = Math.Clamp(localY, 0, layerH);
        var x1 = Math.Clamp(localX + width, 0, layerW);
        var y1 = Math.Clamp(localY + height, 0, layerH);
        var w = x1 - x0;
        var h = y1 - y0;
        if (w < 1 || h < 1)
            return null;

        var bounds = new Rectangle(x0, y0, w, h);
        EditDocument(d =>
        {
            d.ActiveLayer.Pixels.Mutate(ctx => ctx.Crop(bounds));
            d.ActiveLayer.X += x0;
            d.ActiveLayer.Y += y0;
        });
        return (w, h);
    }

    /// <summary>
    /// Changes the active layer without pushing undo or marking dirty.
    /// </summary>
    public void SelectLayer(int index)
    {
        if (_document is null)
            throw new InvalidOperationException("No image loaded.");

        if (_document.ActiveIndex == index)
            return;

        EndPreview();
        _document.ActiveIndex = index;
        RaiseChanged(SessionChangeKind.Selection);
    }

    /// <summary>
    /// Moves the active layer selection by one step (wraps).
    /// </summary>
    public void SelectAdjacentLayer(int delta)
    {
        if (_document is null || _document.Layers.Count == 0)
            return;

        EndPreview();
        if (delta < 0)
            _document.SelectPrevious();
        else
            _document.SelectNext();
        RaiseChanged(SessionChangeKind.Selection);
    }

    public void BeginCompare()
    {
        if (_original is null || _comparing)
            return;

        EndPreview();
        var composite = GetOriginalComposite();
        _preview = AvaloniaImageBridge.UpdateOrCreate(_preview, composite);
        _comparing = true;
        RaiseChanged(SessionChangeKind.PreviewOnly);
    }

    public void EndCompare()
    {
        if (!_comparing)
            return;

        _comparing = false;
        RefreshPreview();
        RaiseChanged(SessionChangeKind.PreviewOnly);
    }

    /// <summary>
    /// Formats PSNR/SSIM of the committed composite vs the document-open original (same size only).
    /// </summary>
    public string? SimilarityVsOriginalLabel()
    {
        if (_original is null || _composite is null)
            return null;

        var original = GetOriginalComposite();
        if (original.Width != _composite.Width || original.Height != _composite.Height)
            return null;

        var psnr = ImageSimilarity.Psnr(original, _composite);
        var ssim = ImageSimilarity.Ssim(original, _composite);
        var psnrText = double.IsPositiveInfinity(psnr) ? "∞" : $"{psnr:0.0} dB";
        return $"PSNR {psnrText} · SSIM {ssim:0.000}";
    }

    public void ShowAnimationFrame(int index)
    {
        if (_animation is null || _animation.Count == 0)
            return;

        index = Math.Clamp(index, 0, _animation.Count - 1);
        EndPreview();
        _comparing = false;
        _preview = AvaloniaImageBridge.UpdateOrCreate(_preview, _animation[index]);
        _showingAnimationFrame = true;
        RaiseChanged(SessionChangeKind.PreviewOnly);
    }

    public int GetAnimationFrameDelayMs(int index)
    {
        if (_animation is null || _animation.Count == 0)
            return 100;

        index = Math.Clamp(index, 0, _animation.Count - 1);
        var centiseconds = _animation.GetFrameDelayCs(index);
        return centiseconds <= 0 ? 100 : Math.Max(20, centiseconds * 10);
    }

    public void RestoreDocumentPreview()
    {
        if (!_showingAnimationFrame)
            return;
        _showingAnimationFrame = false;
        RefreshPreview();
        RaiseChanged(SessionChangeKind.PreviewOnly);
    }

    /// <summary>
    /// Builds a small preview bitmap of <paramref name="entry"/> on a downscaled active-layer clone.
    /// </summary>
    public WriteableBitmap? CreateFilterVariantThumb(
        FilterEntry entry,
        FilterValues values,
        int maxEdge = 64
    )
    {
        if (_document?.ActiveLayer is null)
            return null;

        var source = _document.ActiveLayer.Pixels;
        if (source.Width <= 0 || source.Height <= 0)
            return null;

        var thumb = AvaloniaImageBridge.CreateThumbnail(source, maxEdge);
        thumb.Mutate(ctx => entry.Apply(ctx, values));
        return AvaloniaImageBridge.ToBitmap(thumb);
    }

    public void Dispose()
    {
        EndPreview();
        _layerMoving = false;
        _paintUndo = null;
        _paintDrew = false;
        ClearPaintDirty();
        _preview?.Dispose();
        _preview = null;
        _previewScratch = null;
        _history.Clear();
        _composite = null;
        _originalComposite = null;
        _document = null;
        _original = null;
        _animation = null;
        _showingAnimationFrame = false;
        IsDirty = false;
    }

    private void Replace(
        LayerDocument document,
        string? path,
        bool clearHistory,
        bool dirty,
        Animation? animation = null
    )
    {
        EndPreview();
        _layerMoving = false;
        _paintUndo = null;
        _paintDrew = false;
        ClearPaintDirty();
        _preview?.Dispose();
        _preview = null;
        _previewScratch = null;
        if (clearHistory)
            _history.Clear();

        _original = document.Clone();
        _originalComposite = null;
        _document = document;
        Path = path;
        IsDirty = dirty;
        _animation = animation is { Count: > 1 } ? animation : null;
        _showingAnimationFrame = false;
        CommitDisplay(SessionChangeKind.Full);
    }

    private void CommitDisplay(SessionChangeKind kind)
    {
        RebuildComposite();
        RefreshPreview();
        RaiseChanged(kind);
    }

    private void RebuildComposite()
    {
        if (_document is null)
        {
            _composite = null;
            return;
        }

        if (
            _composite is not null
            && LayerCompositor.CompositeInto(_document, _composite)
        )
            return;

        _composite = _document.Composite();
    }

    private Image EnsurePreviewScratch(int width, int height)
    {
        if (
            _previewScratch is null
            || _previewScratch.Width != width
            || _previewScratch.Height != height
        )
            _previewScratch = new Image(width, height);
        return _previewScratch;
    }

    /// <summary>
    /// Caps paint/move preview rebuilds to ~60 Hz; call <see cref="FlushPreviewRefresh"/> on end.
    /// </summary>
    private void RequestPreviewRefresh()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var minInterval = System.Diagnostics.Stopwatch.Frequency / 60;
        if (_lastDisplayTimestamp != 0 && now - _lastDisplayTimestamp < minInterval)
            return;

        FlushPreviewRefresh(now);
    }

    private void FlushPreviewRefresh(long timestamp = 0)
    {
        _lastDisplayTimestamp =
            timestamp != 0 ? timestamp : System.Diagnostics.Stopwatch.GetTimestamp();

        var dirtyY0 = _paintDirtyY0;
        var dirtyY1 = _paintDirtyY1;
        var useDirty =
            _paintUndo is not null
            && dirtyY1 > dirtyY0
            && _composite is not null
            && _document is not null
            && LayerCompositor.TryCopyDirtyRows(_document, _composite, dirtyY0, dirtyY1);

        if (useDirty)
        {
            RefreshPreview(dirtyY0, dirtyY1);
            ClearPaintDirty();
        }
        else
        {
            RebuildComposite();
            RefreshPreview();
            ClearPaintDirty();
        }

        RaiseChanged(SessionChangeKind.PreviewOnly);
    }

    private void ExpandPaintDirty(int layerY0, int layerY1)
    {
        if (_document is null)
            return;

        var docY0 = layerY0 + _document.ActiveLayer.Y;
        var docY1 = layerY1 + _document.ActiveLayer.Y;
        if (docY0 < _paintDirtyY0)
            _paintDirtyY0 = docY0;
        if (docY1 > _paintDirtyY1)
            _paintDirtyY1 = docY1;
    }

    private void ClearPaintDirty()
    {
        _paintDirtyY0 = int.MaxValue;
        _paintDirtyY1 = -1;
    }

    private Image GetOriginalComposite()
    {
        if (_original is null)
            throw new InvalidOperationException("No original document.");
        return _originalComposite ??= _original.Composite();
    }

    private void EndPreview()
    {
        Interlocked.Increment(ref _previewGeneration);
        IsPreviewing = false;
        _comparing = false;
        _showingAnimationFrame = false;
    }

    private void RefreshPreview(int y0 = 0, int y1Exclusive = int.MaxValue)
    {
        if (_composite is null)
        {
            _preview?.Dispose();
            _preview = null;
        }
        else
        {
            _preview = AvaloniaImageBridge.UpdateOrCreate(_preview, _composite, y0, y1Exclusive);
        }

        _showingAnimationFrame = false;
    }

    private void RaiseChanged(SessionChangeKind kind) => Changed?.Invoke(this, kind);
}
