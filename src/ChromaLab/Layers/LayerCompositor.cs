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
using ChromaFx.Processing.Filters.Overlays;
using ChromaFx.Processing.Numerics;

namespace ChromaLab.Layers;

/// <summary>
/// Flattens a layer stack bottom→top onto a transparent canvas.
/// </summary>
public static class LayerCompositor
{
    /// <summary>
    /// Composites <paramref name="document"/> into a new image (document size).
    /// </summary>
    public static Image Composite(LayerDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (TryFastPathSingleLayer(document, out var fast))
            return fast;

        var canvas = new Image(document.Width, document.Height);
        var first = true;

        foreach (var layer in document.Layers)
        {
            if (!layer.Visible || layer.Opacity <= 0f)
                continue;

            if (
                first
                && layer.BlendMode == BlendMode.Normal
                && layer.Opacity >= 1f
                && layer.X == 0
                && layer.Y == 0
                && layer.Pixels.Width == document.Width
                && layer.Pixels.Height == document.Height
            )
            {
                canvas = layer.Pixels.Clone();
                first = false;
                continue;
            }

            BlendLayer(canvas, layer);
            first = false;
        }

        return canvas;
    }

    /// <summary>
    /// Composites into an existing buffer of matching document size. Clears
    /// <paramref name="target"/> first. Returns false when sizes differ.
    /// </summary>
    public static bool CompositeInto(LayerDocument document, Image target)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(target);
        if (target.Width != document.Width || target.Height != document.Height)
            return false;

        if (TryGetOpaqueFullCanvasLayer(document, out var only))
        {
            for (var y = 0; y < document.Height; y++)
                only.Pixels.GetRowSpan(y).CopyTo(target.GetRowSpan(y));
            return true;
        }

        target.PixelSpan.Clear();
        foreach (var layer in document.Layers)
        {
            if (!layer.Visible || layer.Opacity <= 0f)
                continue;
            BlendLayer(target, layer);
        }

        return true;
    }

    /// <summary>
    /// When the document is a single opaque Normal full-canvas layer matching
    /// <paramref name="composite"/> size, copies rows
    /// [<paramref name="y0"/>, <paramref name="y1Exclusive"/>) from that layer into
    /// the composite. Returns false when a full recompose is required.
    /// </summary>
    public static bool TryCopyDirtyRows(
        LayerDocument document,
        Image composite,
        int y0,
        int y1Exclusive
    )
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(composite);

        if (
            composite.Width != document.Width
            || composite.Height != document.Height
            || !TryGetOpaqueFullCanvasLayer(document, out var layer)
        )
            return false;

        if (y0 < 0)
            y0 = 0;
        if (y1Exclusive > document.Height)
            y1Exclusive = document.Height;
        if (y0 >= y1Exclusive)
            return true;

        var src = layer.Pixels;
        for (var y = y0; y < y1Exclusive; y++)
            src.GetRowSpan(y).CopyTo(composite.GetRowSpan(y));
        return true;
    }

    private static bool TryFastPathSingleLayer(LayerDocument document, out Image result)
    {
        result = null!;
        if (!TryGetOpaqueFullCanvasLayer(document, out var only))
        {
            // Empty stack → transparent canvas; otherwise fall through to blend path.
            RasterLayer? any = null;
            foreach (var layer in document.Layers)
            {
                if (!layer.Visible || layer.Opacity <= 0f)
                    continue;
                any = layer;
                break;
            }

            if (any is null)
            {
                result = new Image(document.Width, document.Height);
                return true;
            }

            return false;
        }

        result = only.Pixels.Clone();
        return true;
    }

    private static bool TryGetOpaqueFullCanvasLayer(LayerDocument document, out RasterLayer layer)
    {
        layer = null!;
        RasterLayer? only = null;
        foreach (var candidate in document.Layers)
        {
            if (!candidate.Visible || candidate.Opacity <= 0f)
                continue;
            if (only is not null)
                return false;
            only = candidate;
        }

        if (
            only is null
            || only.BlendMode != BlendMode.Normal
            || only.Opacity < 1f
            || only.X != 0
            || only.Y != 0
            || only.Pixels.Width != document.Width
            || only.Pixels.Height != document.Height
        )
            return false;

        layer = only;
        return true;
    }

    private static void BlendLayer(Image canvas, RasterLayer layer)
    {
        var opacity = Math.Clamp(layer.Opacity, 0f, 1f);
        var src = layer.Pixels;

        var destX = layer.X;
        var destY = layer.Y;
        var srcX = 0;
        var srcY = 0;
        var w = src.Width;
        var h = src.Height;

        if (destX < 0)
        {
            if (destX == int.MinValue)
                return;
            srcX = -destX;
            w += destX;
            destX = 0;
        }

        if (destY < 0)
        {
            if (destY == int.MinValue)
                return;
            srcY = -destY;
            h += destY;
            destY = 0;
        }

        if ((long)destX + w > canvas.Width)
            w = canvas.Width - destX;
        if ((long)destY + h > canvas.Height)
            h = canvas.Height - destY;

        if (w <= 0 || h <= 0)
            return;

        var sourceRect = new Rectangle(srcX, srcY, w, h);
        var targetRect = new Rectangle(destX, destY, w, h);
        Blend
            .SharingOverlay(src, opacity, layer.BlendMode, sourceRect)
            .Apply(canvas, targetRect);
    }
}
