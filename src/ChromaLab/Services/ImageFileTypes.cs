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

using Avalonia.Platform.Storage;
using ChromaFx.IO;
using ChromaFx.Native;

namespace ChromaLab.Services;

/// <summary>
/// Shared open/drop file filters for still images and OpenRaster.
/// Built from <see cref="ImageFormats.Registered"/> plus Lab-only <c>.ora</c>.
/// </summary>
public static class ImageFileTypes
{
    private static readonly Lazy<HashSet<string>> ExtensionsLazy = new(BuildExtensions);

    public static HashSet<string> Extensions => ExtensionsLazy.Value;

    public static FilePickerFileType PickerType =>
        new("Images")
        {
            Patterns = Extensions
                .Select(e => "*" + e)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
        };

    public static bool IsSupportedPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        return Extensions.Contains(Path.GetExtension(path));
    }

    private static HashSet<string> BuildExtensions()
    {
        // Ensure Native ModuleInitializer has registered WebP/AVIF/JXL before we snapshot.
        NativeFormats.EnsureRegistered();

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".ora" };
        foreach (var format in ImageFormats.Registered)
        {
            foreach (var ext in format.Extensions)
            {
                if (!string.IsNullOrWhiteSpace(ext))
                    set.Add(ext.StartsWith('.') ? ext : "." + ext);
            }
        }

        return set;
    }
}
