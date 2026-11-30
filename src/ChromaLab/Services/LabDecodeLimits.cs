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

namespace ChromaLab.Services;

/// <summary>
/// Decode limit profiles for interactive open vs unattended bulk.
/// </summary>
internal static class LabDecodeLimits
{
    /// <summary>Interactive open/drop — library safe defaults.</summary>
    public static DecodeLimits Interactive { get; } = DecodeLimits.SafeDefault;

    /// <summary>Stricter profile for folder bulk processing.</summary>
    public static DecodeLimits Bulk { get; } =
        new()
        {
            MaxPixels = 16_000_000,
            MaxTotalPixels = 64_000_000,
            MaxInputBytes = 128L * 1024 * 1024,
            MaxChunkBytes = DecodeLimits.SafeDefault.MaxChunkBytes,
            MaxFrames = 2_000,
            MaxJpegScans = DecodeLimits.SafeDefault.MaxJpegScans,
        };
}
