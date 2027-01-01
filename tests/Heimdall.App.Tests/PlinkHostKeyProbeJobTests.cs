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

using System.IO;
using System.Runtime.InteropServices;
using Heimdall.App.Services;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Microsoft.Win32.SafeHandles;

namespace Heimdall.App.Tests;

/// <summary>
/// The host key probe ends with Heimdall: it joins the kill-on-close job as soon as it starts.
/// </summary>
[Collection(PlinkJobAccountingCollection.Name)]
public sealed class PlinkHostKeyProbeJobTests
{
    private const int JobObjectBasicAccountingInformation = 1;
    private const string ProbeHost = "probe.contoso.local";
    private const int ProbeTimeoutMs = 10000;

    [Fact]
    public async Task TheHostKeyProbeJoinsTheJobBeforeItsInputIsClosed()
    {
        string cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        uint before = TotalProcessesInJob();

        await PlinkHostKeyProbe.ProbeAsync(
            cmd, ProbeHost, DefaultPorts.Ssh, null, ProbeTimeoutMs, CancellationToken.None, new InMemoryPuttySessionRegistry());

        Assert.True(TotalProcessesInJob() >= before + 1);
    }

    [Fact]
    public async Task ACancelledProbeIsACancellationAndNotAMissingHostKey()
    {
        string cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        using CancellationTokenSource cancellationSource = new();
        await cancellationSource.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PlinkHostKeyProbe.ProbeAsync(
            cmd, ProbeHost, DefaultPorts.Ssh, null, ProbeTimeoutMs, cancellationSource.Token, new InMemoryPuttySessionRegistry()));
    }

    private static uint TotalProcessesInJob()
    {
        SafeFileHandle? job = PlinkProcessJob.JobHandleForTests;
        Assert.NotNull(job);
        Assert.True(QueryInformationJobObject(
            job,
            JobObjectBasicAccountingInformation,
            out BasicAccounting info,
            (uint)Marshal.SizeOf<BasicAccounting>(),
            IntPtr.Zero));
        return info.TotalProcesses;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(
        SafeFileHandle job,
        int informationClass,
        out BasicAccounting information,
        uint informationLength,
        IntPtr returnLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }
}

/// <summary>
/// The job is one per process, so a test that counts what joined it must not run beside another
/// that starts a plink.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PlinkJobAccountingCollection
{
    public const string Name = "PlinkJobAccounting";
}
