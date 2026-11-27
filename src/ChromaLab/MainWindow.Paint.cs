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

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FxColor = ChromaFx.Core.Colors.Color;
using MediaColor = Avalonia.Media.Color;

namespace ChromaLab;

public partial class MainWindow
{
    private static readonly FxColor[] FgPresets =
    [
        new(0, 0, 0),
        new(255, 255, 255),
        new(255, 0, 0),
        new(0, 180, 0),
        new(30, 120, 220),
        new(240, 180, 0),
        new(160, 60, 200),
    ];

    private FxColor _fgColor = new(0, 0, 0);
    private int _fgPresetIndex;

    private void WirePaintUi()
    {
        EyedropperToolButton.Click += (_, _) => SetCanvasTool(CanvasTool.Eyedropper);
        FillToolButton.Click += (_, _) => SetCanvasTool(CanvasTool.Fill);
        PencilToolButton.Click += (_, _) => SetCanvasTool(CanvasTool.Pencil);
        FgSwatch.PointerPressed += (_, e) =>
        {
            CycleFgPreset();
            e.Handled = true;
        };
        StrokeSizeSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty)
                return;
            StrokeSizeText.Text = $"{(int)StrokeSizeSlider.Value}";
        };
        RefreshFgSwatch();
    }

    private int StrokeSize => Math.Max(1, (int)Math.Round(StrokeSizeSlider.Value));

    private void SetFgColor(FxColor color, bool trackPreset = false)
    {
        _fgColor = color;
        if (trackPreset)
        {
            var idx = Array.FindIndex(
                FgPresets,
                c => c.Red == color.Red && c.Green == color.Green && c.Blue == color.Blue
            );
            if (idx >= 0)
                _fgPresetIndex = idx;
        }

        RefreshFgSwatch();
    }

    private void CycleFgPreset()
    {
        _fgPresetIndex = (_fgPresetIndex + 1) % FgPresets.Length;
        SetFgColor(FgPresets[_fgPresetIndex]);
        StatusText.Text = $"Foreground · {FormatFgHex(_fgColor)}";
    }

    private void RefreshFgSwatch()
    {
        FgSwatch.Background = new SolidColorBrush(
            MediaColor.FromArgb(_fgColor.Alpha, _fgColor.Red, _fgColor.Green, _fgColor.Blue)
        );
        FgHexText.Text = FormatFgHex(_fgColor);
    }

    private static string FormatFgHex(FxColor c) => $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";

    private bool TryDocPoint(PointerEventArgs e, out int docX, out int docY)
    {
        var p = e.GetPosition(PreviewImage);
        docX = (int)Math.Floor(p.X);
        docY = (int)Math.Floor(p.Y);
        var size = PreviewPixelSize();
        if (size is null)
            return false;
        return docX >= 0 && docY >= 0 && docX < size.Value.Width && docY < size.Value.Height;
    }

    private void ApplyEyedropperAt(int docX, int docY)
    {
        if (!_session.TrySampleComposite(docX, docY, out var color))
        {
            StatusText.Text = "Eyedropper — click the image";
            return;
        }

        SetFgColor(color);
        StatusText.Text = $"Eyedropper · {FormatFgHex(color)}";
    }

    private void ApplyFillAt(int docX, int docY)
    {
        try
        {
            var region = CurrentFilterRegion();
            var ok = _session.FloodFillActiveLayer(_fgColor, docX, docY, region);
            StatusText.Text = ok
                ? region is null
                    ? $"Fill · {FormatFgHex(_fgColor)}"
                    : $"Fill · {FormatFgHex(_fgColor)} · selection"
                : "Fill missed the active layer";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Fill failed: {ex.Message}";
        }
    }

    private void BeginPencilAt(int docX, int docY)
    {
        StopAnimationPlayback(restoreDocument: true);
        CancelPreviewWork();
        if (!_session.BeginPaintStroke(_fgColor, docX, docY, StrokeSize))
        {
            StatusText.Text = "Pencil missed the active layer";
            return;
        }

        StatusText.Text = $"Pencil · {FormatFgHex(_fgColor)} · {StrokeSize}px";
    }

    private void ContinuePencilAt(int docX, int docY)
    {
        if (!_session.IsPainting)
            return;
        _session.AppendPaintStroke(_fgColor, docX, docY, StrokeSize);
        StatusText.Text = $"Pencil · {FormatFgHex(_fgColor)} · {StrokeSize}px";
    }

    private void FinishPencilStroke()
    {
        if (!_session.IsPainting)
            return;
        var changed = _session.EndPaintStroke();
        StatusText.Text = changed
            ? $"Pencil · {FormatFgHex(_fgColor)}"
            : "Pencil — drag on the active layer";
    }

    private void CancelOrEndPaint(bool commit)
    {
        if (!_session.IsPainting)
            return;
        if (commit)
            FinishPencilStroke();
        else
        {
            _session.CancelPaintStroke(commit: false);
            StatusText.Text = "Pencil cancelled";
        }
    }
}
