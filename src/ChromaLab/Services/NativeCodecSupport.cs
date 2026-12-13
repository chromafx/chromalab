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

using ChromaFx.Native;

namespace ChromaLab.Services;

/// <summary>
/// Lab façade over <see cref="NativeFormats.TryProbe"/> so Export can show a missing-native hint.
/// </summary>
internal static class NativeCodecSupport
{
    public static bool IsAvailable
    {
        get
        {
            EnsureProbed();
            return NativeFormats.IsAvailable;
        }
    }

    public static string Detail
    {
        get
        {
            EnsureProbed();
            return NativeFormats.Detail;
        }
    }

    /// <summary>
    /// Loads the Native assembly (registers WebP/AVIF/JXL) and probes RID binaries.
    /// Safe to call more than once.
    /// </summary>
    public static void EnsureProbed() => NativeFormats.TryProbe(out _);
}
