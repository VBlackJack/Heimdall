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
using System.Windows;
using Heimdall.App.Theming;
using Heimdall.App.ViewModels.Dialogs;
using ICSharpCode.AvalonEdit.Document;

namespace Heimdall.App.Views.Dialogs;

/// <summary>
/// Lists the unsaved remote edits kept on this computer, with a read-only preview of the selected
/// one. Everything it does is the view model's: this class shows the preview text, closes when
/// asked, and lets go of the text when it closes.
/// </summary>
public partial class RecoveredEditsDialog : Window
{
    private RecoveredEditsDialogViewModel? _viewModel;

    /// <summary>Creates the dialog.</summary>
    public RecoveredEditsDialog()
    {
        InitializeComponent();
        WindowThemeHelper.ApplyCurrentTheme(this);
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => KeptEditsGrid.Focus();
        Closed += OnClosed;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach();
        _viewModel = e.NewValue as RecoveredEditsDialogViewModel;
        if (_viewModel is null)
        {
            ShowPreview(string.Empty);
            return;
        }

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.CloseRequested += OnCloseRequested;
        ShowPreview(_viewModel.PreviewText);
    }

    private void Detach()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.CloseRequested -= OnCloseRequested;
        _viewModel = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is not null
            && string.Equals(e.PropertyName, nameof(RecoveredEditsDialogViewModel.PreviewText), StringComparison.Ordinal))
        {
            ShowPreview(_viewModel.PreviewText);
        }
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    // A fresh document per selection: no undo history of an earlier text stays behind.
    private void ShowPreview(string text) => Preview.Document = new TextDocument(text);

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel?.NotifyClosed();
        ShowPreview(string.Empty);
        DataContext = null;
    }
}
