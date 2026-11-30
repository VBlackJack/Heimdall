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

using Heimdall.App.ViewModels;
using Heimdall.Sftp;

namespace Heimdall.App.Services;

/// <summary>
/// Reports a failed save of the integrated editor in the two places the user can look: the pane's
/// status line and the editor's own notice area.
/// </summary>
/// <remarks>
/// The editor overlay collapses the pane's status line, so a failure reported only there is
/// invisible exactly when the user is looking at the text they just failed to save. What is
/// logged is the exception type, the verdict of a metadata refusal and the remote path (masked by
/// the logger), never the exception message: a remote refusal can quote an account name.
/// </remarks>
internal static class InlineSaveFailureReporter
{
    /// <summary>Reports one failed save.</summary>
    /// <param name="sftp">The pane's view model, which words the failure and shows it in the status line.</param>
    /// <param name="editorReport">Shows the reason in the editor and logs the detail it is given.</param>
    /// <param name="remotePath">The destination the save was for.</param>
    /// <param name="ex">The failure.</param>
    public static void Report(
        EmbeddedSftpViewModel sftp,
        Action<string, string> editorReport,
        string remotePath,
        Exception ex)
    {
        ArgumentNullException.ThrowIfNull(sftp);
        ArgumentNullException.ThrowIfNull(editorReport);
        ArgumentNullException.ThrowIfNull(ex);

        // Not logged by the describer: the editor report below writes the one line of this failure.
        string message = sftp.DescribeTransferError(ex, logUnrecognised: false);
        sftp.SetErrorStatus(message);
        editorReport(message, $"{remotePath} [{Tag(ex)}]");
    }

    /// <summary>The type of the failure, with the verdict of a metadata refusal and the inner type of a wrapped one.</summary>
    internal static string Tag(Exception ex)
    {
        return ex switch
        {
            SftpMetadataPreservationException refusal => $"{ex.GetType().Name}:{refusal.Verdict}",
            SftpSudoNotRunException notRun => Tag(notRun.Refusal),
            SudoBatchStoppedException stopped => Tag(stopped.StoppingFailure),
            _ => ex.GetType().Name,
        };
    }
}
