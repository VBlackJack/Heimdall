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

using System.ComponentModel;
using System.Runtime.InteropServices;
using Heimdall.Core.Network;

namespace Heimdall.Core.Tests;

/// <summary>
/// Pins the guard that refuses a filled table whose usable size cannot even hold the row-count header.
/// </summary>
public sealed class TcpListenerOwnershipProbeHeaderGuardTests
{
    private const uint Success = 0;
    private const uint ErrorInsufficientBuffer = 122;
    private const uint ErrorInvalidData = 13;
    private const int CountHeaderSize = sizeof(uint);
    private const int AllocatedTableSize = 100;

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    public void LoadRows_ReportedSizeBelowHeader_IsRefusedAsInvalidDataAndFreesBuffer(bool ipv6, int reportedSize)
    {
        using var native = new HeaderFakeNative(reportedSize, count: 0);

        Win32Exception error = Assert.Throws<Win32Exception>(() => Load(native, ipv6));

        Assert.Equal((int)ErrorInvalidData, error.NativeErrorCode);
        Assert.Equal(1, native.SizedCalls);
        native.AssertNothingLeaked();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadRows_ReportedSizeExactlyHeader_AcceptsAnEmptyTable(bool ipv6)
    {
        using var native = new HeaderFakeNative(CountHeaderSize, count: 0);

        int rows = Load(native, ipv6);

        Assert.Equal(0, rows);
        Assert.Equal(1, native.SizedCalls);
        native.AssertNothingLeaked();
    }

    [Fact]
    public void LoadRows_ReportedSizeExactlyHeaderWithOneRowAnnounced_IsRefused()
    {
        using var native = new HeaderFakeNative(CountHeaderSize, count: 1);

        Win32Exception error = Assert.Throws<Win32Exception>(() => Load(native, ipv6: false));

        Assert.Equal((int)ErrorInvalidData, error.NativeErrorCode);
        native.AssertNothingLeaked();
    }

    private static int Load(HeaderFakeNative native, bool ipv6)
        => ipv6
            ? WindowsTcpListenerOwnershipProbe.LoadTcp6Rows(native).Count
            : WindowsTcpListenerOwnershipProbe.LoadTcp4Rows(native).Count;

    /// <summary>
    /// Answers the size query with a fixed allocation size, then succeeds on the sized call while
    /// reporting a chosen size and writing a chosen row count into the header.
    /// </summary>
    private sealed class HeaderFakeNative : WindowsTcpListenerOwnershipProbe.ITcpTableNative, IDisposable
    {
        private readonly int _reportedSize;
        private readonly int _count;
        private readonly HashSet<IntPtr> _live = [];

        public HeaderFakeNative(int reportedSize, int count)
        {
            _reportedSize = reportedSize;
            _count = count;
        }

        public int SizedCalls { get; private set; }

        public uint GetExtendedTcpTable(IntPtr tcpTable, ref int outputBufferLength, int addressFamily)
        {
            if (tcpTable == IntPtr.Zero)
            {
                outputBufferLength = AllocatedTableSize;
                return ErrorInsufficientBuffer;
            }

            SizedCalls++;
            Marshal.WriteInt32(tcpTable, _count);
            outputBufferLength = _reportedSize;
            return Success;
        }

        public IntPtr Allocate(int size)
        {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            _live.Add(buffer);
            return buffer;
        }

        public void Free(IntPtr buffer)
        {
            Assert.True(_live.Remove(buffer), "Freed a buffer that is not live.");
            Marshal.FreeHGlobal(buffer);
        }

        public void AssertNothingLeaked() => Assert.Empty(_live);

        public void Dispose()
        {
            foreach (IntPtr buffer in _live)
            {
                Marshal.FreeHGlobal(buffer);
            }

            _live.Clear();
        }
    }
}
