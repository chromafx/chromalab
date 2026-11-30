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

using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using ChromaFx.Core;
using ChromaFx.IO;
using ChromaFx.IO.Encoders;
using ChromaFx.Processing.Filters.Overlays;
using ChromaLab.Layers;

namespace ChromaLab.Services.Ora;

/// <summary>
/// OpenRaster (.ora) read/write for <see cref="LayerDocument"/> (lab-only; not ChromaFx.IO).
/// Nested &lt;stack&gt; groups are flattened on import. Adjustment/filter layers are skipped.
/// </summary>
public static class OraCodec
{
    public const string MimeType = "image/openraster";

    private static readonly PngEncoder Png = new();

    public static bool IsOraPath(string path) =>
        path.EndsWith(".ora", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads an OpenRaster file into a flat layer document.</summary>
    public static LayerDocument Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    public static LayerDocument Read(Stream stream) => Read(stream, OraLimits.SafeDefault);

    internal static LayerDocument Read(Stream stream, OraLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > limits.MaxZipEntries)
            throw new InvalidDataException(
                $"ORA has too many zip entries ({zip.Entries.Count} > {limits.MaxZipEntries})."
            );

        long totalUncompressed = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length < 0 || entry.Length > limits.MaxEntryUncompressedBytes)
                throw new InvalidDataException(
                    $"ORA entry '{entry.FullName}' is too large ({entry.Length} bytes)."
                );
            totalUncompressed += entry.Length;
            if (totalUncompressed > limits.MaxTotalUncompressedBytes)
                throw new InvalidDataException("ORA archive uncompressed size exceeds the limit.");
        }

        var mime = zip.GetEntry("mimetype");
        if (mime is not null)
        {
            var text = ReadEntryText(mime, maxBytes: 256).Trim();
            if (!string.Equals(text, MimeType, StringComparison.Ordinal))
                throw new InvalidDataException($"Unexpected ORA mimetype: '{text}'.");
        }

        var stackEntry =
            zip.GetEntry("stack.xml")
            ?? throw new InvalidDataException("ORA archive is missing stack.xml.");

        XDocument xml;
        using (var stackStream = OpenBounded(stackEntry, limits.MaxStackXmlBytes))
        using (
            var reader = XmlReader.Create(
                stackStream,
                new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = limits.MaxStackXmlBytes,
                    MaxCharactersFromEntities = 0,
                }
            )
        )
            xml = XDocument.Load(reader);

        var imageEl =
            xml.Root
            ?? throw new InvalidDataException("stack.xml has no root.");
        if (
            !string.Equals(imageEl.Name.LocalName, "image", StringComparison.OrdinalIgnoreCase)
        )
            throw new InvalidDataException("stack.xml root must be <image>.");

        var width = ReadRequiredPositiveInt(imageEl, "w");
        var height = ReadRequiredPositiveInt(imageEl, "h");
        if (width > limits.MaxCanvasWidth || height > limits.MaxCanvasHeight)
            throw new InvalidDataException(
                $"ORA canvas {width}×{height} exceeds {limits.MaxCanvasWidth}×{limits.MaxCanvasHeight}."
            );
        if ((long)width * height > limits.MaxCanvasPixels)
            throw new InvalidDataException(
                $"ORA canvas {width}×{height} exceeds MaxCanvasPixels {limits.MaxCanvasPixels}."
            );

        var doc = new LayerDocument(width, height);
        var layerLimits = limits.ToLayerDecodeLimits();

        var rootStack =
            imageEl.Elements().FirstOrDefault(e => e.Name.LocalName == "stack")
            ?? throw new InvalidDataException("stack.xml is missing a root <stack>.");

        // OpenRaster: first child = uppermost. Collect top→bottom then reverse to bottom→top.
        var flat = new List<RasterLayer>();
        var decodedBySrc = new Dictionary<string, Image>(StringComparer.Ordinal);
        long totalLayerPixels = 0;
        CollectLayers(zip, rootStack, flat, decodedBySrc, ref totalLayerPixels, limits, layerLimits, depth: 0);
        flat.Reverse();
        foreach (var layer in flat)
            doc.AddLayerInternal(layer);

        if (doc.Layers.Count == 0)
        {
            // Viewing fallback: mergedimage.png
            var merged = zip.GetEntry("mergedimage.png");
            if (merged is null)
                throw new InvalidDataException("ORA has no layers and no mergedimage.png.");
            using var ms = OpenBounded(merged, limits.MaxEntryUncompressedBytes);
            var image = Image.Load(ms, layerLimits);
            return LayerDocument.FromImage(image, "Merged");
        }

        doc.SetActiveIndexInternal(doc.Layers.Count - 1);
        return doc;
    }

    /// <summary>Writes a flat OpenRaster archive (mimetype first, uncompressed).</summary>
    public static void Write(string path, LayerDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(tempPath))
                Write(stream, document);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }
        }
    }

    public static void Write(Stream stream, LayerDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);

        // Spec: mimetype must be the first entry and stored (no compression).
        var mimeEntry = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
        using (var mimeStream = mimeEntry.Open())
        using (var writer = new StreamWriter(mimeStream))
            writer.Write(MimeType);

        var layerEls = new List<XElement>();
        // stack.xml wants uppermost first; our list is bottom→top.
        for (var i = document.Layers.Count - 1; i >= 0; i--)
        {
            var layer = document.Layers[i];
            var fileName = $"data/layer{i:D4}.png";
            var entry = zip.CreateEntry(fileName, CompressionLevel.Optimal);
            using (var entryStream = entry.Open())
                layer.Pixels.Save(entryStream, Png);

            layerEls.Add(
                new XElement(
                    "layer",
                    new XAttribute("name", layer.Name),
                    new XAttribute("src", fileName),
                    new XAttribute("x", layer.X),
                    new XAttribute("y", layer.Y),
                    new XAttribute(
                        "opacity",
                        layer.Opacity.ToString("0.###", CultureInfo.InvariantCulture)
                    ),
                    new XAttribute("visibility", layer.Visible ? "visible" : "hidden"),
                    new XAttribute("composite-op", ToCompositeOp(layer.BlendMode))
                )
            );
        }

        var stackXml = new XDocument(
            new XElement(
                "image",
                new XAttribute("version", "0.0.3"),
                new XAttribute("w", document.Width),
                new XAttribute("h", document.Height),
                new XElement("stack", layerEls)
            )
        );

        var stackEntry = zip.CreateEntry("stack.xml", CompressionLevel.Optimal);
        using (var stackStream = stackEntry.Open())
            stackXml.Save(stackStream);

        var merged = document.Composite();
        var mergedEntry = zip.CreateEntry("mergedimage.png", CompressionLevel.Optimal);
        using (var mergedStream = mergedEntry.Open())
            merged.Save(mergedStream, Png);
    }

    private static void CollectLayers(
        ZipArchive zip,
        XElement stack,
        List<RasterLayer> into,
        Dictionary<string, Image> decodedBySrc,
        ref long totalLayerPixels,
        OraLimits limits,
        DecodeLimits layerLimits,
        int depth
    )
    {
        if (depth > limits.MaxStackDepth)
            throw new InvalidDataException(
                $"ORA stack nesting exceeds MaxStackDepth {limits.MaxStackDepth}."
            );

        // First element = uppermost; walk in document order.
        foreach (var child in stack.Elements())
        {
            var local = child.Name.LocalName;
            if (local.Equals("stack", StringComparison.OrdinalIgnoreCase))
            {
                CollectLayers(
                    zip,
                    child,
                    into,
                    decodedBySrc,
                    ref totalLayerPixels,
                    limits,
                    layerLimits,
                    depth + 1
                );
                continue;
            }

            if (!local.Equals("layer", StringComparison.OrdinalIgnoreCase))
                continue; // skip text / filter proposals

            if (into.Count >= limits.MaxLayers)
                throw new InvalidDataException(
                    $"ORA layer count exceeds MaxLayers {limits.MaxLayers}."
                );

            var src =
                (string?)child.Attribute("src")
                ?? throw new InvalidDataException("ORA layer is missing src.");
            Image pixels;
            if (decodedBySrc.TryGetValue(src, out var cached))
            {
                pixels = cached.Clone();
            }
            else
            {
                var entry =
                    zip.GetEntry(src)
                    ?? throw new InvalidDataException($"ORA layer data missing: {src}");
                using var ms = OpenBounded(entry, limits.MaxEntryUncompressedBytes);
                pixels = Image.Load(ms, layerLimits);
                decodedBySrc[src] = pixels;
            }

            // Count every layer instance (including shared-src clones) against the budget.
            totalLayerPixels += (long)pixels.Width * pixels.Height;
            if (totalLayerPixels > limits.MaxTotalLayerPixels)
                throw new InvalidDataException(
                    $"ORA total layer pixels exceeds MaxTotalLayerPixels {limits.MaxTotalLayerPixels}."
                );

            var rawName =
                (string?)child.Attribute("name") ?? Path.GetFileNameWithoutExtension(src);
            var name = SanitizeLayerName(rawName);
            var layer = new RasterLayer(name, pixels)
            {
                X = Math.Clamp(ReadInt(child, "x", 0), -limits.MaxOffset, limits.MaxOffset),
                Y = Math.Clamp(ReadInt(child, "y", 0), -limits.MaxOffset, limits.MaxOffset),
                Opacity = ReadFloat(child, "opacity", 1f),
                Visible = ReadVisibility(child),
                BlendMode = FromCompositeOp((string?)child.Attribute("composite-op")),
            };
            into.Add(layer);
        }
    }

    private static MemoryStream OpenBounded(ZipArchiveEntry entry, long maxBytes)
    {
        if (entry.Length > maxBytes)
            throw new InvalidDataException(
                $"ORA entry '{entry.FullName}' is too large ({entry.Length} bytes)."
            );

        using var entryStream = entry.Open();
        var ms = new MemoryStream();
        var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            long total = 0;
            while (true)
            {
                var read = entryStream.Read(rented, 0, rented.Length);
                if (read == 0)
                    break;
                total += read;
                if (total > maxBytes)
                    throw new InvalidDataException(
                        $"ORA entry '{entry.FullName}' exceeded the uncompressed size limit."
                    );
                ms.Write(rented, 0, read);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }

        ms.Position = 0;
        return ms;
    }

    private static string ReadEntryText(ZipArchiveEntry entry, int maxBytes)
    {
        using var ms = OpenBounded(entry, maxBytes);
        using var reader = new StreamReader(ms);
        return reader.ReadToEnd();
    }

    private static string SanitizeLayerName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Layer";
        Span<char> buffer = stackalloc char[Math.Min(name.Length, 256)];
        var n = 0;
        foreach (var ch in name)
        {
            if (n >= buffer.Length)
                break;
            if (char.IsControl(ch))
                continue;
            buffer[n++] = ch;
        }
        return n == 0 ? "Layer" : new string(buffer[..n]);
    }

    private static int ReadRequiredPositiveInt(XElement el, string name)
    {
        var attr = el.Attribute(name) ?? throw new InvalidDataException($"Missing {name}.");
        if (
            !int.TryParse(
                attr.Value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var v
            )
            || v < 1
        )
            throw new InvalidDataException($"Invalid {name}: {attr.Value}");
        return v;
    }

    private static int ReadInt(XElement el, string name, int fallback)
    {
        var attr = el.Attribute(name);
        if (attr is null)
            return fallback;
        return int.TryParse(attr.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? v
            : fallback;
    }

    private static float ReadFloat(XElement el, string name, float fallback)
    {
        var attr = el.Attribute(name);
        if (attr is null)
            return fallback;
        if (
            !float.TryParse(
                attr.Value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var v
            ) || !float.IsFinite(v)
        )
            return fallback;
        return Math.Clamp(v, 0f, 1f);
    }

    private static bool ReadVisibility(XElement el)
    {
        var v = (string?)el.Attribute("visibility");
        if (string.IsNullOrEmpty(v))
            return true;
        return !v.Equals("hidden", StringComparison.OrdinalIgnoreCase)
            && !v.Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    private static string ToCompositeOp(BlendMode mode) =>
        mode switch
        {
            BlendMode.Multiply => "svg:multiply",
            BlendMode.Screen => "svg:screen",
            BlendMode.Overlay => "svg:overlay",
            BlendMode.SoftLight => "svg:soft-light",
            _ => "svg:src-over",
        };

    private static BlendMode FromCompositeOp(string? op)
    {
        if (string.IsNullOrEmpty(op))
            return BlendMode.Normal;

        // Accept with or without svg: prefix.
        var key = op.Contains(':') ? op[(op.IndexOf(':') + 1)..] : op;
        return key.ToLowerInvariant() switch
        {
            "multiply" => BlendMode.Multiply,
            "screen" => BlendMode.Screen,
            "overlay" => BlendMode.Overlay,
            "soft-light" => BlendMode.SoftLight,
            _ => BlendMode.Normal,
        };
    }
}
