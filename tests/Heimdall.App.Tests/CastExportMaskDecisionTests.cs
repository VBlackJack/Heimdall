/*
 * Copyright 2026 Julien Bombled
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

using Heimdall.App.Services;
using Xunit;

namespace Heimdall.App.Tests;

public sealed class CastExportMaskDecisionTests
{
    [Fact]
    public void NullChoice_IsCancel()
        => Assert.Equal(CastExportMaskChoice.Cancel, CastExportMaskDecision.FromChoice(null));

    [Fact]
    public void MaskIndex_IsMask()
        => Assert.Equal(CastExportMaskChoice.Mask, CastExportMaskDecision.FromChoice(CastExportMaskDecision.MaskIndex));

    [Fact]
    public void UnmaskedIndex_IsUnmasked()
        => Assert.Equal(CastExportMaskChoice.Unmasked, CastExportMaskDecision.FromChoice(CastExportMaskDecision.UnmaskedIndex));

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void OutOfRangeIndex_IsCancel(int index)
        => Assert.Equal(CastExportMaskChoice.Cancel, CastExportMaskDecision.FromChoice(index));

    [Fact]
    public void Choices_AreInIndexOrder()
    {
        var labels = CastExportMaskDecision.Choices(key => "L:" + key);

        Assert.Equal(2, labels.Count);
        Assert.Equal("L:CastRecordMaskChoiceMask", labels[CastExportMaskDecision.MaskIndex]);
        Assert.Equal("L:CastRecordMaskChoiceUnmasked", labels[CastExportMaskDecision.UnmaskedIndex]);
    }
}
