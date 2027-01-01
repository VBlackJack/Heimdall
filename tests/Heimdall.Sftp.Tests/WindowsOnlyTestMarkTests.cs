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

using System.Reflection;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// The whole project runs on Linux for the POSIX facts. The tests below need Windows: they
/// start a Windows program as the external editor, read a Windows path, or rely on a file
/// that is held open refusing to be read or deleted. They must be skipped elsewhere, or
/// the Linux run is red whatever the root scripts do.
/// </summary>
public sealed class WindowsOnlyTestMarkTests
{
    public static TheoryData<Type, string> TestsThatNeedWindows() => new()
    {
        { typeof(AtomicLocalFileTests), nameof(AtomicLocalFileTests.Replace_DoesNotWaitToRetryOnceCancelled) },
        { typeof(RemoteFileEditorLifecycleTests), nameof(RemoteFileEditorLifecycleTests.CloseEdit_EditorStillRunning_KeepsTheStagedCopy) },
        { typeof(RemoteFileEditorLifecycleTests), nameof(RemoteFileEditorLifecycleTests.CloseEdit_EditorExited_DeletesTheStagedCopy) },
        { typeof(RemoteFileEditorKeeperTests), nameof(RemoteFileEditorKeeperTests.ACleanCloseWhoseEditorMayStillRun_MarksTheCopyWithItsIdentity_AndStoresNothing) },
        { typeof(RemoteFileEditorKeeperTests), nameof(RemoteFileEditorKeeperTests.AReopenSwap_MarksTheOldCopyOfAHandOffEditor_EvenWithNothingUnsent) },
        { typeof(RemoteFileEditorKeeperTests), nameof(RemoteFileEditorKeeperTests.PreserveUnsentNow_StoresOnlyTheUnsentCopy_EndsNothing_AndLinksTheLaterKeep) },
        { typeof(RemoteFileEditorKeeperTests), nameof(RemoteFileEditorKeeperTests.IsHandOffLauncher_NamesTheEditorsThatOutliveTheirProcess) },
        { typeof(RemoteFileEditorKeeperLogTests), nameof(RemoteFileEditorKeeperLogTests.ACleanupThatCannotDeleteALockedCopy_LogsTheTypeAndTheHResultOnly) },
        { typeof(RemoteFileEditorKeeperLogTests), nameof(RemoteFileEditorKeeperLogTests.AnUploadTaskThatFaults_LogsTheTypeAndTheHResultOnly) },
        { typeof(RemoteFileEditorWatchHandOffTests), nameof(RemoteFileEditorWatchHandOffTests.AReopenSwapOfAHandOffEditor_HandsTheOldCopyOver) },
        { typeof(RemoteFileEditorSaveSendTests), nameof(RemoteFileEditorSaveSendTests.AFileStillBeingWritten_IsNotSentAndIsRetried) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.FailedReopenDownload_LeavesTheOldSessionRegisteredWithItsCopy) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.FailedReopenDownload_ResumesTheOldWatcher) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.SuccessfulReopen_SwapsTheSessionAndMovesTheTransitionsForTheCloseAndTheOpen) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.Reopen_WaitsForAnUploadInFlightBeforeTheNewDownload) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.Reopen_TheOldUploadEventArrivesWhileTheOldSessionIsStillTheRegisteredOne) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.SuccessfulReopen_ReleasesTheOldSessionOutsideTheRegistryLock) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.ReopenWhoseOldSessionWasClosedDuringTheDownload_StillRegistersAndWatchesTheNewOne) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.ASaveDuringTheReopenDownload_IsNotUploadedByThePausedSession) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.Reopen_WaitsForTheUploadSemaphoreOfTheOldSession) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.ASaveMadeWhilePaused_FollowedByAFailedReopen_IsArmedAgain) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.ASudoReopenThatFailsBeforeAnyConnection_LeavesTheOldSessionResumed) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.ReopenOfASudoSession_ReplacesItLikeAnyOther) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.ACancellationDuringTheWaitForAnUpload_LeavesTheOldSessionResumed) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.AReopenWhileAConflictQuestionIsOpen_CancelsTheQuestionAndKeepsTheUnsentCopy) },
        { typeof(RemoteFileEditorReopenTests), nameof(RemoteFileEditorReopenTests.AReleaseThatFailsAfterTheSwap_IsNotAFailedOpen) },
    };

    [Theory]
    [MemberData(nameof(TestsThatNeedWindows))]
    public void ATestThatNeedsWindows_IsSkippedElsewhere(Type testClass, string testName)
    {
        MethodInfo method = testClass.GetMethod(testName)!;

        FactAttribute mark = method.GetCustomAttributes<FactAttribute>(inherit: false).Single();

        Assert.StartsWith("Windows", mark.GetType().Name, StringComparison.Ordinal);
        Assert.Equal(OperatingSystem.IsWindows(), mark.Skip is null);
    }
}
