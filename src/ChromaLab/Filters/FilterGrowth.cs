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

namespace ChromaLab.Filters;

/// <summary>
/// Estimates integer output scale for catalog filters that grow the canvas.
/// </summary>
internal static class FilterGrowth
{
    /// <summary>
    /// Returns 1 when the filter does not grow dimensions; otherwise the integer scale factor.
    /// </summary>
    public static long ScaleFactor(string filterId, IReadOnlyDictionary<string, object?>? parms)
    {
        return filterId switch
        {
            "scale2x" or "hq2x" or "eagle" or "scale2xsai" => 2,
            "scale3x" or "hq3x" => 3,
            "scale4x" or "hq4x" => 4,
            "resize" => EstimateResizeScale(parms),
            _ => 1,
        };
    }

    /// <summary>
    /// Computes expected output size for <paramref name="filterId"/> applied to
    /// <paramref name="width"/>×<paramref name="height"/>. Returns false on overflow.
    /// </summary>
    public static bool TryEstimateOutputSize(
        string filterId,
        IReadOnlyDictionary<string, object?>? parms,
        int width,
        int height,
        out int outWidth,
        out int outHeight
    )
    {
        outWidth = width;
        outHeight = height;
        var scale = ScaleFactor(filterId, parms);
        if (scale <= 1)
            return true;

        try
        {
            var w = checked(width * scale);
            var h = checked(height * scale);
            if (w > int.MaxValue || h > int.MaxValue)
                return false;
            outWidth = (int)w;
            outHeight = (int)h;
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static long EstimateResizeScale(IReadOnlyDictionary<string, object?>? parms)
    {
        if (parms is null || !parms.TryGetValue("scale", out var boxed) || boxed is null)
            return 1;
        try
        {
            var s = Convert.ToSingle(boxed, System.Globalization.CultureInfo.InvariantCulture);
            if (!float.IsFinite(s) || s <= 1f)
                return 1;
            return (long)Math.Ceiling(Math.Clamp(s, 1f, 4f));
        }
        catch
        {
            return 1;
        }
    }
}
