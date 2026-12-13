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

using Heimdall.Core.Security.Vault;

namespace Heimdall.Core.Tests.Vault;

public sealed class VaultDekHolderTests
{
    private static readonly TimeSpan CallbackGateTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DisposeHoldWindow = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan TaskCompletionTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Dispose_WaitsForInFlightTryUseKey_ThenZeroesAndRejectsSubsequentCalls()
    {
        byte[] originalKey = new byte[VaultCipher.KeySizeBytes];
        for (int i = 0; i < originalKey.Length; i++)
        {
            originalKey[i] = (byte)(i + 1);
        }

        using VaultDekHolder holder = new(originalKey);
        using ManualResetEventSlim callbackStarted = new(initialState: false);
        using ManualResetEventSlim releaseCallback = new(initialState: false);

        Task<byte[]?> useTask = Task.Run(() =>
        {
            bool entered = holder.TryUseKey(
                (callbackStarted, releaseCallback),
                static (key, gates) =>
                {
                    gates.callbackStarted.Set();
                    Assert.True(gates.releaseCallback.Wait(CallbackGateTimeout));
                    return key.ToArray();
                },
                out byte[]? copiedKey);

            return entered ? copiedKey : null;
        });

        try
        {
            Assert.True(callbackStarted.Wait(TaskCompletionTimeout));

            Task disposeTask = Task.Run(holder.Dispose);

            Task firstCompleted = await Task.WhenAny(disposeTask, Task.Delay(DisposeHoldWindow))
                .WaitAsync(TaskCompletionTimeout);
            Assert.NotSame(disposeTask, firstCompleted);
            Assert.False(disposeTask.IsCompleted);

            releaseCallback.Set();

            byte[]? observedKey = await useTask.WaitAsync(TaskCompletionTimeout);
            Assert.NotNull(observedKey);
            Assert.Equal(originalKey, observedKey);

            await disposeTask.WaitAsync(TaskCompletionTimeout);
            Assert.True(holder.IsDisposed);

            bool afterDispose = holder.TryUseKey(0, static (key, _) => key.Length, out int length);
            Assert.False(afterDispose);
            Assert.Equal(0, length);
        }
        finally
        {
            releaseCallback.Set();
        }
    }
}
