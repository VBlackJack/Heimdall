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

using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Heimdall.App.Services;
using Heimdall.App.ViewModels.Tools;
using Heimdall.Core.Codecs;

namespace Heimdall.App.Tests;

/// <summary>
/// A tool command bound to a button must report its end on the thread that owns the button: the
/// services answer from a pool thread once the input is large.
/// </summary>
public sealed class ToolCommandThreadAffinityTests
{
    private static readonly TimeSpan RunBound = TimeSpan.FromSeconds(30);

    [Fact]
    public void JsonFormatter_AnswerFromAPoolThread_LeavesBothButtonsEnabled()
    {
        RunOnDispatcher(() =>
        {
            PendingJsonService service = new();
            using JsonFormatterViewModel vm = new(service);
            vm.InputText = "{}";
            Button prettify = new() { Command = vm.PrettifyCommand };
            Button minify = new() { Command = vm.MinifyCommand };

            Task run = vm.PrettifyCommand.ExecuteAsync(null);
            _ = Task.Run(() => service.Answer.SetResult(
                new JsonFormatResult(JsonFormatStatus.Success, "{}", string.Empty, null, null)));
            Pump(run);

            Assert.True(prettify.IsEnabled);
            Assert.True(minify.IsEnabled);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Base64_AnswerFromAPoolThread_LeavesBothButtonsEnabled(bool decode)
    {
        RunOnDispatcher(() =>
        {
            PendingBase64Service service = new();
            using Base64ToolViewModel vm = new(service);
            vm.InputText = "YWJj";
            Button encodeButton = new() { Command = vm.EncodeCommand };
            Button decodeButton = new() { Command = vm.DecodeCommand };

            Task run = (decode ? vm.DecodeCommand : vm.EncodeCommand).ExecuteAsync(null);
            _ = Task.Run(() =>
            {
                service.Encoded.TrySetResult("YWJj");
                service.Decoded.TrySetResult([1, 2, 3]);
            });
            Pump(run);

            Assert.True(encodeButton.IsEnabled);
            Assert.True(decodeButton.IsEnabled);
        });
    }

    // Runs the dispatcher until the task ends, so that its continuation can come back to this thread.
    private static void Pump(Task task)
    {
        DispatcherFrame frame = new();
        _ = Task.WhenAny(task, Task.Delay(RunBound)).ContinueWith(
            _ => frame.Continue = false,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        Assert.True(task.IsCompleted, "The run did not end.");
        task.GetAwaiter().GetResult();

        // The command reports its own end in a continuation queued on this dispatcher.
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    private static void RunOnDispatcher(Action action)
    {
        Exception? exception = null;
        Thread thread = new(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception is not null)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }

    private sealed class PendingJsonService : IJsonFormatterToolService
    {
        public TaskCompletionSource<JsonFormatResult> Answer { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<JsonFormatResult> FormatAsync(string input, bool indented, CancellationToken cancellationToken)
            => Answer.Task;
    }

    private sealed class PendingBase64Service : IBase64ToolService
    {
        public TaskCompletionSource<string> Encoded { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<byte[]> Decoded { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string> EncodeAsync(byte[] data, bool urlSafe, CancellationToken ct) => Encoded.Task;

        public Task<byte[]> DecodeAsync(string base64, bool urlSafe, CancellationToken ct) => Decoded.Task;

        public Task<FileLoadOutcome> LoadFileAsync(string path, long maxBytes, CancellationToken ct)
            => throw new NotSupportedException();

        public Task SaveFileAsync(string path, byte[] data, CancellationToken ct)
            => throw new NotSupportedException();
    }
}
