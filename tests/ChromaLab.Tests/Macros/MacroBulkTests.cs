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

using ChromaFx.IO.Encoders;
using ChromaLab.Macros;
using ChromaLab.Tests.Helpers;

namespace ChromaLab.Tests.Macros;

public class MacroBulkTests
{
    [Fact]
    public void EnumerateInputs_Skips_Ora_And_Gif()
    {
        var exts = MacroBulk.InputExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(".ora", exts);
        Assert.DoesNotContain(".gif", exts);
        Assert.Contains(".png", exts);

        using var temp = new TestImages.TempDir();
        TestImages.SavePng(TestImages.Solid(4, 4, TestImages.Red), temp.Path);
        TestImages.SaveGif(TestImages.Solid(4, 4, TestImages.Blue), temp.Path);
        File.WriteAllText(Path.Combine(temp.Path, "stack.ora"), "not-a-real-ora");
        File.WriteAllText(Path.Combine(temp.Path, "notes.txt"), "ignore");

        var files = MacroBulk.EnumerateInputs(temp.Path);
        Assert.Single(files);
        Assert.EndsWith(".png", files[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnumerateInputs_Missing_Folder_Returns_Empty()
    {
        Assert.Empty(MacroBulk.EnumerateInputs(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public void BuildOutputPath_Uses_Stem_Suffix_And_Extension()
    {
        var path = MacroBulk.BuildOutputPath("/out", "/in/photo.PNG", "jpg", "-macro");
        Assert.Equal(Path.GetFullPath(Path.Combine("/out", "photo-macro.jpg")), path);
    }

    [Fact]
    public void BuildOutputPath_Rejects_Traversal_Suffix()
    {
        Assert.ThrowsAny<Exception>(() =>
            MacroBulk.BuildOutputPath("/out", "/in/photo.PNG", "jpg", "../escape")
        );
    }

    [Fact]
    public async Task ProcessAsync_Succeeds_On_Png()
    {
        using var input = new TestImages.TempDir();
        using var output = new TestImages.TempDir();
        TestImages.SavePng(TestImages.Solid(8, 8, TestImages.Green), input.Path);

        var macro = InvertMacro();
        var (ok, failed) = await MacroBulk.ProcessAsync(
            input.Path,
            output.Path,
            macro,
            new PngEncoder(),
            ".png",
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Equal(1, ok);
        Assert.Equal(0, failed);
        Assert.True(File.Exists(Path.Combine(output.Path, "image-macro.png")));
    }

    [Fact]
    public async Task ProcessAsync_Continues_After_PerFile_Failure()
    {
        using var input = new TestImages.TempDir();
        using var output = new TestImages.TempDir();
        TestImages.SavePng(TestImages.Solid(6, 6, TestImages.Cyan), input.Path);
        await File.WriteAllBytesAsync(
            Path.Combine(input.Path, "bad.png"),
            "not-a-png"u8.ToArray(),
            TestContext.Current.CancellationToken
        );

        var reports = new List<MacroBulkProgress>();
        // Progress<T> posts to SynchronizationContext and can drop callbacks in the test host.
        var progress = new SyncProgress<MacroBulkProgress>(reports.Add);

        var (ok, failed) = await MacroBulk.ProcessAsync(
            input.Path,
            output.Path,
            InvertMacro(),
            new PngEncoder(),
            ".png",
            progress: progress,
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Equal(1, ok);
        Assert.Equal(1, failed);
        Assert.Equal(2, reports.Count);
        Assert.Contains(reports, r => r.Error is not null);
        Assert.Contains(reports, r => r.Error is null);
        Assert.True(File.Exists(Path.Combine(output.Path, "image-macro.png")));
        Assert.False(File.Exists(Path.Combine(output.Path, "bad-macro.png")));
    }

    private static MacroDefinition InvertMacro() =>
        new()
        {
            Name = "invert-test",
            Steps = [new MacroStep("invert", new Dictionary<string, object?>())],
        };

    private sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
