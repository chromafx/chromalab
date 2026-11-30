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

namespace ChromaLab.Services.Ora;

/// <summary>
/// Bounds for untrusted OpenRaster archives.
/// </summary>
internal sealed class OraLimits
{
    public static OraLimits SafeDefault { get; } = new();

    public int MaxCanvasWidth { get; init; } = 16_384;
    public int MaxCanvasHeight { get; init; } = 16_384;
    public long MaxCanvasPixels { get; init; } = DecodeLimits.SafeDefault.MaxPixels;
    public int MaxLayers { get; init; } = 256;
    public long MaxTotalLayerPixels { get; init; } = 128_000_000;
    public long MaxEntryUncompressedBytes { get; init; } = DecodeLimits.SafeDefault.MaxInputBytes;
    public long MaxTotalUncompressedBytes { get; init; } = 1024L * 1024 * 1024;
    public int MaxZipEntries { get; init; } = 4_096;
    public int MaxStackDepth { get; init; } = 32;
    public long MaxStackXmlBytes { get; init; } = 4L * 1024 * 1024;
    public int MaxOffset { get; init; } = 65_536;

    public DecodeLimits ToLayerDecodeLimits() =>
        new()
        {
            MaxPixels = MaxCanvasPixels,
            MaxTotalPixels = MaxTotalLayerPixels,
            MaxWidth = MaxCanvasWidth,
            MaxHeight = MaxCanvasHeight,
            MaxInputBytes = MaxEntryUncompressedBytes,
            MaxChunkBytes = DecodeLimits.SafeDefault.MaxChunkBytes,
            MaxFrames = 1,
            MaxJpegScans = DecodeLimits.SafeDefault.MaxJpegScans,
        };
}
