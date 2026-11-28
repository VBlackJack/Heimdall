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

namespace Heimdall.Ssh;

/// <summary>
/// Says which tunnel a loss belongs to: the registry key it was tracked under, and the port the
/// user knows it by. The two differ for a remote-only (<c>-R</c>) tunnel, which is tracked under a
/// negative key and shown by its remote bind port.
/// </summary>
/// <param name="TrackingKey">Key the lost tunnel was registered under (<see cref="TunnelInfo.EffectiveTrackingKey"/>).</param>
/// <param name="ReportedPort">Port to show the user: the remote bind port of a <c>-R</c> tunnel, else the local port.</param>
public sealed record TunnelLossNotice(int TrackingKey, int ReportedPort);
