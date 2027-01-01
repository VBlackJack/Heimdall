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

using Heimdall.App.Views.Dialogs;

namespace Heimdall.App.Tests;

// The recording player is an owned window: the lock overlay of the main window does not cover it,
// so it has to leave the screen itself. Closing under one of its own native pickers is unsafe.
public sealed class AsciinemaPlayerLockResponseTests
{
    [Theory]
    [InlineData(false, false, "None")]
    [InlineData(false, true, "None")]
    [InlineData(true, false, "CloseNow")]
    [InlineData(true, true, "CloseAfterPicker")]
    public void ResolveLockResponse_ClosesOnLock_AndWaitsForAnOpenPicker(
        bool locked, bool pickerOpen, string expected)
    {
        Assert.Equal(expected, AsciinemaPlayerDialog.ResolveLockResponse(locked, pickerOpen).ToString());
    }
}
