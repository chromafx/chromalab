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

using ChromaFx.Core.Exceptions;
using ChromaLab.Macros;
using ChromaLab.Tests.Helpers;

namespace ChromaLab.Tests.Macros;

public class MacroRunnerTests
{
    [Fact]
    public void Validate_Known_Unknown_And_Throw()
    {
        Assert.Null(
            MacroRunner.Validate(
                new MacroDefinition
                {
                    Steps =
                    [
                        new MacroStep("invert", new Dictionary<string, object?>()),
                        new MacroStep("posterize", new Dictionary<string, object?> { ["divisions"] = 4 }),
                    ],
                }
            )
        );

        var error = MacroRunner.Validate(
            new MacroDefinition
            {
                Steps =
                [
                    new MacroStep("invert", new Dictionary<string, object?>()),
                    new MacroStep("not-a-filter", new Dictionary<string, object?>()),
                    new MacroStep("also-missing", new Dictionary<string, object?>()),
                ],
            }
        );
        Assert.NotNull(error);
        Assert.Contains("not-a-filter", error);
        Assert.Contains("also-missing", error);

        Assert.Throws<InvalidOperationException>(() =>
            MacroRunner.ValidateOrThrow(
                new MacroDefinition { Steps = [new MacroStep("nope", new Dictionary<string, object?>())] }
            )
        );
    }

    [Fact]
    public void Apply_Runs_Known_Steps_On_Image()
    {
        var image = TestImages.SolidRgb(8, 8, 200, 100, 50);
        var macro = new MacroDefinition
        {
            Steps = [new MacroStep("invert", new Dictionary<string, object?>())],
        };
        MacroRunner.Apply(image, macro, TestContext.Current.CancellationToken);
        var after = image.PixelSpan[0];
        Assert.Equal(55, after.Red);
        Assert.Equal(155, after.Green);
        Assert.Equal(205, after.Blue);
    }

    [Fact]
    public void Apply_Rejects_Scale_Past_Bulk_Pixel_Budget()
    {
        // 1024² → scale4x → 4096² = 16.7M pixels (> Bulk MaxPixels 16M).
        var image = TestImages.SolidRgb(1024, 1024, 10, 20, 30);
        var macro = new MacroDefinition
        {
            Steps = [new MacroStep("scale4x", new Dictionary<string, object?>())],
        };
        Assert.Throws<ImageException>(() =>
            MacroRunner.Apply(image, macro, TestContext.Current.CancellationToken)
        );
    }
}
