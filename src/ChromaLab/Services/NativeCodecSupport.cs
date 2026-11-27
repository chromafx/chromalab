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
using ChromaFx.IO;
using ChromaFx.Native;
using ChromaFx.Native.Encoders;

namespace ChromaLab.Services;

/// <summary>
/// Ensures <c>ChromaFx.Native</c> is loaded (ModuleInitializer registers formats) and
/// probes whether RID native binaries are available for this machine.
/// </summary>
internal static class NativeCodecSupport
{
    private static bool _probed;
    private static bool _available;
    private static string _detail = "Native codecs not probed";

    public static bool IsAvailable
    {
        get
        {
            EnsureProbed();
            return _available;
        }
    }

    public static string Detail
    {
        get
        {
            EnsureProbed();
            return _detail;
        }
    }

    /// <summary>
    /// Loads the Native assembly (registers WebP/AVIF/JXL) and smoke-tests a 1×1 WebP encode.
    /// Safe to call more than once.
    /// </summary>
    public static void EnsureProbed()
    {
        if (_probed)
            return;

        try
        {
            // Touch a public Native type so ModuleInitializer runs before any Image.Load.
            _ = NativeFormats.WebP;

            var img = new Image(1, 1);
            using var ms = new MemoryStream();
            img.Save(ms, new WebPEncoder { Lossless = true });
            if (ms.Length < 12)
                throw new InvalidOperationException("WebP encode produced an empty buffer.");

            ms.Position = 0;
            _ = Image.Load(ms);

            _available = true;
            _detail = "Native WebP / AVIF / JPEG XL ready";
        }
        catch (Exception ex)
        {
            _available = false;
            _detail =
                "Native codecs unavailable — run chromafx/native/build.sh (local) or use a NuGet build with RID assets. "
                + ex.Message;
        }

        _probed = true;
    }
}
