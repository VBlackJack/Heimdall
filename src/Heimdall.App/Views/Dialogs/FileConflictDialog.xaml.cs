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

using System.Windows;
using System.Windows.Threading;
using Heimdall.App.Theming;
using Heimdall.App.ViewModels.Dialogs;

namespace Heimdall.App.Views.Dialogs;

/// <summary>Modal dialog for resolving a complete batch of file collisions.</summary>
public partial class FileConflictDialog : Window
{
    private FileConflictDialogViewModel? _viewModel;

    public FileConflictDialog()
    {
        InitializeComponent();
        WindowThemeHelper.ApplyCurrentTheme(this);
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => ApplyButton.Focus();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
        }

        _viewModel = e.NewValue as FileConflictDialogViewModel;
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested += OnCloseRequested;
        }
    }

    private void OnCloseRequested(bool accepted)
    {
        DialogResult = accepted;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
        }

        DataContextChanged -= OnDataContextChanged;
        base.OnClosed(e);
    }
}

/// <summary>Production presenter for the WPF batch-conflict dialog.</summary>
internal sealed class WpfFileConflictDialogPresenter : IFileConflictDialogPresenter
{
    public Task<FileConflictDialogResult?> ShowAsync(FileConflictDialogViewModel viewModel)
        => ShowAsync(viewModel, CancellationToken.None);

    public async Task<FileConflictDialogResult?> ShowAsync(
        FileConflictDialogViewModel viewModel,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        if (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        // Awaited, never Invoke: a caller on a pool thread must not hold the UI thread hostage.
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        return dispatcher is null || dispatcher.CheckAccess()
            ? Show(viewModel, cancellationToken)
            : await dispatcher.InvokeAsync(() => Show(viewModel, cancellationToken));
    }

    private static FileConflictDialogResult? Show(
        FileConflictDialogViewModel viewModel,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var dialog = new FileConflictDialog
        {
            DataContext = viewModel,
            Owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
                ?? Application.Current?.MainWindow,
        };

        // A batch that was cancelled takes its question off the screen.
        using CancellationTokenRegistration registration = cancellationToken.Register(
            () => _ = dialog.Dispatcher.BeginInvoke(new Action(dialog.Close)));

        bool? accepted = dialog.ShowDialog();
        return accepted == true && !cancellationToken.IsCancellationRequested ? viewModel.Result : null;
    }
}
