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

namespace Heimdall.Terminal;

/// <summary>
/// A session that keeps the end of its standard error for whoever has to explain why the process
/// ended. The text still reaches the data event; this is a second, bounded copy.
/// </summary>
public interface IStandardErrorTailSource
{
    /// <summary>
    /// Returns the tail read so far, after waiting up to <paramref name="drainTimeout"/> for the
    /// standard error stream to reach its end, so the last line of a process that has just exited
    /// is not missed. Returns an empty tail when the session never started or is disposed.
    /// </summary>
    StandardErrorTail ReadStandardErrorTail(TimeSpan drainTimeout);
}
