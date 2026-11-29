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
using ChromaFx.Core.Colors;
using ChromaFx.IO.Encoders;
using ChromaLab.Filters;
using ChromaLab.Macros;
using ChromaLab.Services;
using ChromaLab.Tests.Helpers;

namespace ChromaLab.Tests.Services;

public class ImageSessionTests
{
    /// <summary>
    /// Runs session work on a thread-pool thread with no sync context so
    /// <see cref="ImageSession"/>'s <c>ConfigureAwait(true)</c> cannot dead-lock.
    /// </summary>
    private static Task RunSession(Func<Task> body) =>
        Task.Run(async () =>
        {
            AvaloniaApp.Init();
            SynchronizationContext.SetSynchronizationContext(null);
            await body().ConfigureAwait(false);
        });

    [Fact]
    public Task Open_Mutate_Undo_Redo_Tracks_Dirty() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(16, 16, TestImages.Red), temp.Path);
            using var session = new ImageSession();
            SessionChangeKind? last = null;
            session.Changed += (_, kind) => last = kind;

            await session.OpenAsync(path).ConfigureAwait(false);
            Assert.True(session.HasImage);
            Assert.False(session.IsDirty);
            Assert.Equal(SessionChangeKind.Full, last);

            await session
                .MutateAsync(ctx =>
                {
                    var invert = FilterCatalog.All.First(e => e.Id == "invert");
                    invert.Apply(ctx, invert.CreateDefaultValues());
                })
                .ConfigureAwait(false);
            Assert.True(session.IsDirty);
            Assert.True(session.CanUndo);
            Assert.NotNull(session.Preview);

            Assert.True(session.Undo());
            Assert.True(session.CanRedo);
            Assert.True(session.Redo());
        });

    [Fact]
    public Task EditDocument_Raises_Full_And_SelectLayer_Raises_Selection() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(8, 8, TestImages.Blue), temp.Path);
            using var session = new ImageSession();
            var kinds = new List<SessionChangeKind>();
            session.Changed += (_, kind) => kinds.Add(kind);

            await session.OpenAsync(path).ConfigureAwait(false);
            session.EditDocument(d => d.AddEmptyLayer("L2"));
            Assert.Contains(SessionChangeKind.Full, kinds);
            Assert.Equal(2, session.Document!.Layers.Count);

            kinds.Clear();
            session.SelectLayer(0);
            Assert.Equal([SessionChangeKind.Selection], kinds);
            Assert.True(session.IsDirty);
        });

    [Fact]
    public Task ApplyMacroAsync_Is_Single_Undo_Step() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(8, 8, TestImages.Green), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            var macro = new MacroDefinition
            {
                Name = "Invert twice",
                Steps =
                [
                    new MacroStep("invert", new Dictionary<string, object?>()),
                    new MacroStep("invert", new Dictionary<string, object?>()),
                ],
            };
            await session.ApplyMacroAsync(macro).ConfigureAwait(false);
            Assert.True(session.IsDirty);
            Assert.True(session.CanUndo);
            Assert.True(session.Undo());
            Assert.False(session.CanUndo);
        });

    [Fact]
    public Task ResizeCanvas_And_CropActiveLayer() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(20, 20, TestImages.Purple), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            session.ResizeCanvas(40, 30);
            Assert.Equal(40, session.Document!.Width);
            Assert.Equal(30, session.Document.Height);
            Assert.Equal(20, session.Document.ActiveLayer.Pixels.Width);

            var crop = session.CropActiveLayer(2, 3, 10, 8);
            Assert.Equal((10, 8), crop);
            Assert.Equal(10, session.Document.ActiveLayer.Pixels.Width);
            Assert.Equal(8, session.Document.ActiveLayer.Pixels.Height);
            Assert.Equal(2, session.Document.ActiveLayer.X);
            Assert.Equal(3, session.Document.ActiveLayer.Y);
        });

    [Fact]
    public Task ClearPreview_After_PreviewAsync_Does_Not_Throw() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(8, 8, TestImages.Teal), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            var invert = FilterCatalog.All.First(e => e.Id == "invert");
            await session
                .PreviewAsync(ctx => invert.Apply(ctx, invert.CreateDefaultValues()))
                .ConfigureAwait(false);
            Assert.True(session.IsPreviewing);
            session.ClearPreview();
            Assert.False(session.IsPreviewing);
        });

    [Fact]
    public void CropController_Normalize_And_Commit()
    {
        var crop = new CropController();
        var normalized = CropController.Normalize(new Avalonia.Point(10, 2), new Avalonia.Point(4, 8));
        Assert.Equal(4, normalized.X);
        Assert.Equal(2, normalized.Y);
        Assert.Equal(6, normalized.Width);
        Assert.Equal(6, normalized.Height);

        crop.Begin(new Avalonia.Point(1, 1));
        Assert.True(crop.IsDragging);
        crop.Commit(new Avalonia.Rect(2, 3, 5, 7), bitmapWidth: 20, bitmapHeight: 20);
        Assert.False(crop.IsDragging);
        Assert.True(crop.HasRect);
        Assert.Equal(new Avalonia.Rect(2, 3, 5, 7), crop.Rect);
    }

    [Fact]
    public Task Open_AnimatedGif_Attaches_Playable_Animation_And_Export_Writes_Frames() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SaveAnimatedGif(temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);
            Assert.True(session.HasAnimation);
            Assert.Equal(2, session.AnimationFrameCount);

            var outPath = Path.Combine(temp.Path, "out.gif");
            await session.ExportAsync(outPath, new GifEncoder()).ConfigureAwait(false);
            var loaded = Animation.Load(outPath);
            Assert.Equal(2, loaded.Count);
        });

    [Fact]
    public Task MutateAsync_With_Region_Only_Affects_That_Rect() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(8, 8, TestImages.Red), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            var region = session.MapDocumentRectToActiveLayer(0, 0, 4, 4);
            Assert.NotNull(region);
            await session
                .MutateAsync(
                    ctx =>
                    {
                        var invert = FilterCatalog.All.First(e => e.Id == "invert");
                        invert.Apply(ctx, invert.CreateDefaultValues());
                    },
                    region
                )
                .ConfigureAwait(false);

            var pixels = session.Document!.ActiveLayer.Pixels;
            // Inverted red ≈ cyan in the region; untouched outside.
            Assert.NotEqual(TestImages.Red, pixels[0, 0]);
            Assert.Equal(TestImages.Red, pixels[7, 7]);
        });

    [Fact]
    public Task ActiveLayerMove_Commits_One_Undo_And_Cancel_Restores() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(8, 8, TestImages.Green), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            session.BeginActiveLayerMove();
            session.UpdateActiveLayerMove(5, -3);
            Assert.True(session.IsMovingActiveLayer);
            Assert.Equal(5, session.Document!.ActiveLayer.X);
            Assert.Equal(-3, session.Document.ActiveLayer.Y);
            Assert.True(session.EndActiveLayerMove());
            Assert.False(session.IsMovingActiveLayer);
            Assert.True(session.CanUndo);

            session.BeginActiveLayerMove();
            session.UpdateActiveLayerMove(2, 2);
            session.CancelActiveLayerMove(commit: false);
            Assert.Equal(5, session.Document.ActiveLayer.X);
            Assert.Equal(-3, session.Document.ActiveLayer.Y);

            session.NudgeActiveLayer(1, 0);
            Assert.Equal(6, session.Document.ActiveLayer.X);
        });

    [Fact]
    public Task FloodFill_And_PencilStroke_Mutate_Active_Layer() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(8, 8, TestImages.White), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            Assert.True(session.FloodFillActiveLayer(TestImages.Red, 2, 2));
            Assert.Equal(TestImages.Red, session.Document!.ActiveLayer.Pixels[0, 0]);
            Assert.True(session.CanUndo);

            Assert.True(session.BeginPaintStroke(TestImages.Blue, 1, 1, strokeWidth: 1));
            session.AppendPaintStroke(TestImages.Blue, 5, 1, strokeWidth: 1);
            Assert.True(session.EndPaintStroke());
            Assert.Equal(TestImages.Blue, session.Document.ActiveLayer.Pixels[3, 1]);

            Assert.True(session.TrySampleComposite(0, 0, out var sampled));
            Assert.Equal(TestImages.Red, sampled);
        });

    [Fact]
    public Task SaveAsync_Clears_Dirty_And_Rebinds_Path() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(8, 8, TestImages.Orange), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            await session
                .MutateAsync(ctx =>
                {
                    var invert = FilterCatalog.All.First(e => e.Id == "invert");
                    invert.Apply(ctx, invert.CreateDefaultValues());
                })
                .ConfigureAwait(false);
            Assert.True(session.IsDirty);

            var saveAs = Path.Combine(temp.Path, "saved.png");
            await session.SaveAsync(saveAs, new PngEncoder()).ConfigureAwait(false);
            Assert.False(session.IsDirty);
            Assert.Equal(saveAs, session.Path);

            var reloaded = Image.Load(saveAs);
            Assert.Equal(8, reloaded.Width);
            Assert.NotEqual(TestImages.Orange, reloaded[0, 0]);
        });

    [Fact]
    public Task ExportAsync_Writes_Copy_Without_Changing_Path_Or_Dirty() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(6, 6, TestImages.Yellow), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            await session
                .MutateAsync(ctx =>
                {
                    var invert = FilterCatalog.All.First(e => e.Id == "invert");
                    invert.Apply(ctx, invert.CreateDefaultValues());
                })
                .ConfigureAwait(false);
            Assert.True(session.IsDirty);

            var exportPath = Path.Combine(temp.Path, "export.png");
            await session.ExportAsync(exportPath, new PngEncoder()).ConfigureAwait(false);
            Assert.True(session.IsDirty);
            Assert.Equal(path, session.Path);
            Assert.True(File.Exists(exportPath));
        });

    [Fact]
    public Task SaveAsync_And_ExportAsync_Throw_When_Empty() =>
        RunSession(async () =>
        {
            using var session = new ImageSession();
            var ct = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                session.SaveAsync("/tmp/nope.png", new PngEncoder(), ct)
            );
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                session.ExportAsync("/tmp/nope.png", new PngEncoder(), ct)
            );
        });

    [Fact]
    public Task Compare_Shows_Original_And_Similarity_Label() =>
        RunSession(async () =>
        {
            using var temp = new TestImages.TempDir();
            var path = TestImages.SavePng(TestImages.Solid(8, 8, TestImages.Red), temp.Path);
            using var session = new ImageSession();
            await session.OpenAsync(path).ConfigureAwait(false);

            Assert.Equal("PSNR ∞ · SSIM 1.000", session.SimilarityVsOriginalLabel());

            await session
                .MutateAsync(ctx =>
                {
                    var invert = FilterCatalog.All.First(e => e.Id == "invert");
                    invert.Apply(ctx, invert.CreateDefaultValues());
                })
                .ConfigureAwait(false);

            var label = session.SimilarityVsOriginalLabel();
            Assert.NotNull(label);
            Assert.DoesNotContain('∞', label);
            Assert.Contains("PSNR", label);
            Assert.Contains("SSIM", label);

            session.BeginCompare();
            Assert.True(session.IsComparing);
            session.EndCompare();
            Assert.False(session.IsComparing);
        });
}
