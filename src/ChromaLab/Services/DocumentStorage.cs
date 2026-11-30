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
using ChromaFx.IO.Encoders;
using ChromaLab.Layers;
using ChromaLab.Services.Ora;

namespace ChromaLab.Services;

/// <summary>
/// File open/save helpers for layer documents, flattened stills, and animations.
/// </summary>
internal static class DocumentStorage
{
    private static readonly HashSet<string> AnimationExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".gif",
            ".webp",
            ".avif",
            ".jxl",
        };

    public static bool IsAnimationPath(string path) =>
        AnimationExtensions.Contains(Path.GetExtension(path));

    public static (LayerDocument Doc, Animation? Anim) Load(string path)
    {
        if (OraCodec.IsOraPath(path))
            return (OraCodec.Read(path), null);

        // Prefer a single animation decode for gif/webp/avif/jxl (frame 0 → document).
        if (IsAnimationPath(path))
        {
            try
            {
                var anim = Animation.Load(path, LabDecodeLimits.Interactive);
                if (anim.Count > 0)
                {
                    var doc = LayerDocument.FromImage(anim[0].Clone());
                    return (doc, anim);
                }
            }
            catch
            {
                // Fall through to still Image.Load.
            }
        }

        var image = Image.Load(path, LabDecodeLimits.Interactive);
        return (LayerDocument.FromImage(image), null);
    }

    public static void Write(
        LayerDocument document,
        Image? composite,
        string path,
        IImageEncoder? encoder
    )
    {
        if (OraCodec.IsOraPath(path))
        {
            OraCodec.Write(path, document);
            return;
        }

        if (composite is null)
            throw new ArgumentNullException(nameof(composite));
        WriteFile(composite, path, encoder);
    }

    public static void WriteFile(Image image, string path, IImageEncoder? encoder)
    {
        if (encoder is null)
            image.Save(path);
        else
            image.Save(path, encoder);
    }

    public static void WriteAnimation(Animation animation, string path, IAnimationEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentNullException.ThrowIfNull(encoder);
        animation.Save(path, encoder);
    }
}
