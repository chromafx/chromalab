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

using ChromaFx.Core;

namespace ChromaLab.Layers;

/// <summary>
/// Flat raster layer stack (bottom→top). Nested ORA groups are flattened on import.
/// </summary>
public sealed class LayerDocument
{
    private readonly List<RasterLayer> _layers = [];
    private int _activeIndex;

    public LayerDocument(int width, int height)
    {
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "Document size must be at least 1×1.");
        Width = width;
        Height = height;
    }

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>
    /// Changes the document canvas size. Layer pixel buffers and offsets are unchanged
    /// (compositor clips to the new bounds).
    /// </summary>
    public void SetCanvasSize(int width, int height)
    {
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "Document size must be at least 1×1.");
        Width = width;
        Height = height;
    }

    /// <summary>Layers from bottom (index 0) to top.</summary>
    public IReadOnlyList<RasterLayer> Layers => _layers;

    /// <summary>Index of the layer filters / edits target.</summary>
    public int ActiveIndex
    {
        get => _activeIndex;
        set
        {
            if (_layers.Count == 0)
                throw new InvalidOperationException("Document has no layers.");
            if (value < 0 || value >= _layers.Count)
                throw new ArgumentOutOfRangeException(nameof(value));
            _activeIndex = value;
        }
    }

    public RasterLayer ActiveLayer => _layers[ActiveIndex];

    public string LayerStatusLabel =>
        _layers.Count == 0
            ? "No layers"
            : $"Layer {ActiveIndex + 1}/{_layers.Count} · {ActiveLayer.Name}";

    /// <summary>Single-layer document from a still image (takes ownership of <paramref name="image"/>).</summary>
    public static LayerDocument FromImage(Image image, string layerName = "Background")
    {
        ArgumentNullException.ThrowIfNull(image);
        var doc = new LayerDocument(image.Width, image.Height);
        doc._layers.Add(new RasterLayer(layerName, image));
        doc._activeIndex = 0;
        return doc;
    }

    public Image Composite() => LayerCompositor.Composite(this);

    /// <summary>
    /// Approximate RGBA storage for distinct layer images (shared refs counted once).
    /// </summary>
    public long ApproximatePixelBytes()
    {
        long total = 0;
        var seen = new HashSet<Image>(ReferenceEqualityComparer.Instance);
        foreach (var layer in _layers)
        {
            if (!seen.Add(layer.Pixels))
                continue;
            total += (long)layer.Pixels.Width * layer.Pixels.Height * 4L;
        }

        return total;
    }

    public LayerDocument Clone()
    {
        var copy = new LayerDocument(Width, Height);
        foreach (var layer in _layers)
            copy._layers.Add(layer.Clone());
        copy._activeIndex = Math.Clamp(_activeIndex, 0, Math.Max(0, copy._layers.Count - 1));
        return copy;
    }

    /// <summary>
    /// Preview helper: deep-copies only the active layer; other layers are shared by reference
    /// (composite/blend paths only read them).
    /// </summary>
    public LayerDocument CloneForActivePreview()
    {
        var copy = new LayerDocument(Width, Height);
        var active = Math.Clamp(_activeIndex, 0, Math.Max(0, _layers.Count - 1));
        for (var i = 0; i < _layers.Count; i++)
        {
            copy._layers.Add(
                i == active
                    ? _layers[i].Clone()
                    : new RasterLayer(_layers[i].Name, _layers[i].Pixels)
                    {
                        Visible = _layers[i].Visible,
                        Opacity = _layers[i].Opacity,
                        X = _layers[i].X,
                        Y = _layers[i].Y,
                        BlendMode = _layers[i].BlendMode,
                    }
            );
        }

        copy._activeIndex = active;
        return copy;
    }

    public const int MaxLayers = 256;

    /// <summary>Cap on sum of distinct layer pixel counts (matches ORA import budget).</summary>
    public const long MaxTotalLayerPixels = 128_000_000;

    public void AddLayer(RasterLayer layer, bool makeActive = true)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (_layers.Count >= MaxLayers)
            throw new InvalidOperationException($"Document already has MaxLayers ({MaxLayers}).");
        EnsureLayerPixelBudget(layer.Pixels);
        _layers.Add(layer);
        if (makeActive)
            _activeIndex = _layers.Count - 1;
    }

    public RasterLayer AddEmptyLayer(string? name = null)
    {
        var layer = new RasterLayer(name ?? $"Layer {_layers.Count + 1}", new Image(Width, Height));
        AddLayer(layer);
        return layer;
    }

    public RasterLayer DuplicateActive()
    {
        if (_layers.Count >= MaxLayers)
            throw new InvalidOperationException($"Document already has MaxLayers ({MaxLayers}).");
        EnsureLayerPixelBudget(ActiveLayer.Pixels);
        var clone = ActiveLayer.Clone();
        clone.Name = ActiveLayer.Name + " copy";
        _layers.Insert(ActiveIndex + 1, clone);
        _activeIndex++;
        return clone;
    }

    private void EnsureLayerPixelBudget(Image additional)
    {
        long total = (long)additional.Width * additional.Height;
        var seen = new HashSet<Image>(ReferenceEqualityComparer.Instance) { additional };
        foreach (var layer in _layers)
        {
            if (!seen.Add(layer.Pixels))
                continue;
            total += (long)layer.Pixels.Width * layer.Pixels.Height;
            if (total > MaxTotalLayerPixels)
                break;
        }

        if (total > MaxTotalLayerPixels)
            throw new InvalidOperationException(
                $"Document would exceed MaxTotalLayerPixels ({MaxTotalLayerPixels})."
            );
    }

    /// <summary>Removes the active layer. Keeps at least one layer.</summary>
    public bool TryDeleteActive()
    {
        if (_layers.Count <= 1)
            return false;

        _layers.RemoveAt(_activeIndex);
        if (_activeIndex >= _layers.Count)
            _activeIndex = _layers.Count - 1;
        return true;
    }

    public void SelectPrevious()
    {
        if (_layers.Count == 0)
            return;
        _activeIndex = (_activeIndex + _layers.Count - 1) % _layers.Count;
    }

    public void SelectNext()
    {
        if (_layers.Count == 0)
            return;
        _activeIndex = (_activeIndex + 1) % _layers.Count;
    }

    public void ToggleActiveVisible() => ActiveLayer.Visible = !ActiveLayer.Visible;

    /// <summary>Sets visibility for a layer by index.</summary>
    public void SetVisible(int index, bool visible)
    {
        if (index < 0 || index >= _layers.Count)
            throw new ArgumentOutOfRangeException(nameof(index));
        _layers[index].Visible = visible;
    }

    /// <summary>Sets opacity (0–1) on the active layer.</summary>
    public void SetActiveOpacity(float opacity)
    {
        ActiveLayer.Opacity = Math.Clamp(opacity, 0f, 1f);
    }

    /// <summary>Sets blend mode on the active layer.</summary>
    public void SetActiveBlendMode(ChromaFx.Processing.Filters.Overlays.BlendMode mode)
    {
        ActiveLayer.BlendMode = mode;
    }

    /// <summary>
    /// Moves a layer from <paramref name="fromIndex"/> to <paramref name="toIndex"/> (bottom→top).
    /// Returns false if indices are invalid or unchanged.
    /// </summary>
    public bool TryMoveLayer(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _layers.Count || toIndex < 0 || toIndex >= _layers.Count)
            return false;
        if (fromIndex == toIndex)
            return false;

        var layer = _layers[fromIndex];
        _layers.RemoveAt(fromIndex);
        _layers.Insert(toIndex, layer);

        if (_activeIndex == fromIndex)
            _activeIndex = toIndex;
        else if (fromIndex < _activeIndex && toIndex >= _activeIndex)
            _activeIndex--;
        else if (fromIndex > _activeIndex && toIndex <= _activeIndex)
            _activeIndex++;

        return true;
    }

    /// <summary>Moves the active layer one step toward the top. Returns false if already top.</summary>
    public bool TryMoveActiveUp()
    {
        if (_activeIndex >= _layers.Count - 1)
            return false;
        return TryMoveLayer(_activeIndex, _activeIndex + 1);
    }

    /// <summary>Moves the active layer one step toward the bottom. Returns false if already bottom.</summary>
    public bool TryMoveActiveDown()
    {
        if (_activeIndex <= 0)
            return false;
        return TryMoveLayer(_activeIndex, _activeIndex - 1);
    }

    /// <summary>Used by <see cref="Services.Ora.OraCodec"/> when building from stack.xml (bottom→top).</summary>
    internal void AddLayerInternal(RasterLayer layer) => _layers.Add(layer);

    internal void SetActiveIndexInternal(int index) =>
        _activeIndex = Math.Clamp(index, 0, Math.Max(0, _layers.Count - 1));
}
