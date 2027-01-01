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

namespace Heimdall.App.Services.PostConnect;

public enum PostConnectStepStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Skipped,
    Cancelled,
    Broken
}

public sealed class PostConnectRunProgress
{
    public required int CurrentStepIndex { get; init; }
    public required int TotalSteps { get; init; }
    public required string CurrentStepDisplayText { get; init; }
    public required PostConnectStepStatus Status { get; init; }

    /// <summary>
    /// A sentence to show instead of the status word, for a step whose failure the user can act
    /// on; null otherwise.
    /// </summary>
    public string? ReasonKey { get; init; }
}
