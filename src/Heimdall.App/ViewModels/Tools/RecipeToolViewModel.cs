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

using System.Data;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Heimdall.App.Services;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Recipes;

namespace Heimdall.App.ViewModels.Tools;

/// <summary>What a recipe view needs to run its recipe; every part can be replaced by a fake.</summary>
/// <param name="Runner">Starts the program.</param>
/// <param name="Resolver">Compares the program with the one stored at import.</param>
/// <param name="WorkFolders">Gives each run its own empty folder.</param>
/// <param name="Availability">Says whether the tool may be used right now.</param>
/// <param name="AllowedFolders">Reads the folders the user allowed in Settings, each time a run starts.</param>
/// <param name="Versions">Says whether the recipe the view was built from is still the one that is imported.</param>
/// <param name="UiDispatcher">Runs the rewording of the view on the UI thread when a language change arrives on another one; null runs it where it is raised.</param>
public sealed record RecipeToolServices(
    IRecipeRunner Runner,
    IRecipeProgramResolver Resolver,
    IRecipeWorkFolders WorkFolders,
    IToolAvailability Availability,
    Func<IReadOnlyList<string>> AllowedFolders,
    IRecipeVersions Versions,
    IUiDispatcher? UiDispatcher = null);

/// <summary>
/// The recipe tool: input fields built from the recipe, the session target it reads, one run at a
/// time, and the result of the run in words, text or a grid. It never builds a command line: the
/// values go through <see cref="RecipeExpander"/> and the program through the resolver, and a run
/// that fails either check stops with a reason, before anything is started.
/// </summary>
public sealed partial class RecipeToolViewModel : ObservableObject, IDisposable
{
    private readonly Recipe _recipe;
    private readonly string _storedProgramPath;
    private readonly string _storedSha256;
    private readonly RecipeToolServices _services;
    private readonly RecipeSessionUse _sessionUse;
    private readonly string _toolId;
    private readonly List<RecipeFieldViewModel> _fields;
    private LocalizationManager? _localizer;
    private string? _sessionHost;
    private int? _sessionPort;
    private bool _isSavedEntry;
    private CancellationTokenSource? _runCancellation;
    private Task? _runnerTask;
    private string? _workFolder;
    private RecipeRunResult? _lastResult;
    private bool _programStarted;
    private bool _stoppingBeforeStart;

    // How the message of the last refused run is worded, so a language change can word it again.
    private Func<string>? _generalErrorWording;

    // Held while the runner is started and its task published, and while Dispose reads that task: Dispose can
    // run on another thread than the run once the comparison has left the UI thread, and must never read the
    // task of a runner that has already begun. Never held across a wait or an await.
    private readonly object _runnerGate = new();

    private volatile bool _disposed;

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    private string _description;

    [ObservableProperty]
    private string _provenance = string.Empty;

    [ObservableProperty]
    private string _sessionTargetText = string.Empty;

    /// <summary>
    /// True once the recipe this view was built from was replaced or removed. It stays true: the
    /// view keeps the old recipe and the old program path, and a tab that ran them under the new
    /// recipe name would show the user something other than what runs.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StaleText))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private bool _isStale;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isStatusFailure;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGeneralError))]
    private string _generalError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTruncation))]
    private string _truncationText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    private string _outputText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGrid))]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    [NotifyPropertyChangedFor(nameof(OutputView))]
    private DataTable? _outputTable;

    [ObservableProperty]
    private string _rowCountText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorOutput))]
    private string _errorOutputText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutput))]
    private string _copyText = string.Empty;

    /// <summary>Creates the view model of a recipe.</summary>
    /// <param name="recipe">A recipe that passed the validator.</param>
    /// <param name="storedProgramPath">The path the program resolved to when the recipe was imported.</param>
    /// <param name="storedSha256">The SHA-256 of the bytes that were imported, which is what a later replacement is told apart by.</param>
    /// <param name="services">What running a recipe needs.</param>
    public RecipeToolViewModel(Recipe recipe, string storedProgramPath, string storedSha256, RecipeToolServices services)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(storedProgramPath);
        ArgumentNullException.ThrowIfNull(storedSha256);
        ArgumentNullException.ThrowIfNull(services);

        _recipe = recipe;
        _storedProgramPath = storedProgramPath;
        _storedSha256 = storedSha256;
        _services = services;
        _sessionUse = RecipeSessionUse.Of(recipe);
        _toolId = ToolDescriptor.RecipeIdPrefix + recipe.Id;
        _title = recipe.Name;
        _description = recipe.Description;
        _fields = [.. recipe.Inputs.Select(input => new RecipeFieldViewModel(input, input.Label))];
        _services.Availability.Changed += OnAvailabilityChanged;
        _services.Versions.Changed += OnRecipesChanged;
    }

    /// <summary>The line that says the recipe was replaced or removed; empty while it is the imported one.</summary>
    public string StaleText => IsStale ? T("RecipeStaleMessage") : string.Empty;

    /// <summary>
    /// Compares what this view holds with the recipe that is imported now, and latches
    /// <see cref="IsStale"/> when the recipe is gone or its bytes differ.
    /// </summary>
    /// <returns>True when the view no longer matches the imported recipe.</returns>
    public bool CheckStale()
    {
        if (IsStale)
        {
            return true;
        }

        RecipeStoreEntry? current = _services.Versions.Current(_recipe.Id);
        if (current is not null
            && string.Equals(current.Sha256, _storedSha256, StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.ResolvedProgramPath, _storedProgramPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        FileLogger.Info($"[Recipes] The tab of '{_recipe.Id}' no longer matches the imported recipe");
        IsStale = true;
        return true;
    }

    /// <summary>The input fields, in the order of the recipe.</summary>
    public IReadOnlyList<RecipeFieldViewModel> Fields => _fields;

    /// <summary>True when the recipe reads the host or the port of a session.</summary>
    public bool UsesSession => _sessionUse.UsesSession;

    /// <summary>True when no run is under way.</summary>
    public bool IsIdle => !IsRunning;

    /// <summary>True when the result has a line saying how the run ended.</summary>
    public bool HasStatus => StatusText.Length > 0;

    /// <summary>True when a message explains why the run did not start.</summary>
    public bool HasGeneralError => GeneralError.Length > 0;

    /// <summary>True when the output was cut.</summary>
    public bool HasTruncation => TruncationText.Length > 0;

    /// <summary>True when the output is shown as a grid.</summary>
    public bool ShowGrid => OutputTable is not null;

    /// <summary>True when the output is shown as text.</summary>
    public bool ShowText => OutputTable is null && OutputText.Length > 0;

    /// <summary>The rows of the grid, or null when the output is text.</summary>
    public DataView? OutputView => OutputTable?.DefaultView;

    /// <summary>True when standard error is shown on its own.</summary>
    public bool HasErrorOutput => ErrorOutputText.Length > 0;

    /// <summary>True when there is output to copy.</summary>
    public bool HasOutput => CopyText.Length > 0;

    /// <summary>The program the recipe runs, as resolved when it was imported.</summary>
    public string StoredProgramPath => _storedProgramPath;

    /// <summary>
    /// Takes the session target from the context the tool was opened with, the way a network tool
    /// does, and the localizer; texts are written in the language of the user from here on.
    /// </summary>
    /// <param name="context">The context the tool was opened with, or null.</param>
    /// <param name="localizer">The localizer of the application, or null in a test without one.</param>
    public void Initialize(ToolContext? context, LocalizationManager? localizer)
    {
        if (!ReferenceEquals(_localizer, localizer))
        {
            if (_localizer is not null)
            {
                _localizer.LocaleChanged -= OnLocaleChanged;
            }

            _localizer = localizer;
            if (_localizer is not null)
            {
                _localizer.LocaleChanged += OnLocaleChanged;
            }
        }

        string? host = context?.TargetHost?.Trim();
        _sessionHost = string.IsNullOrEmpty(host) ? null : host;
        _sessionPort = context?.TargetPort is > 0 ? context.TargetPort : null;
        _isSavedEntry = context?.IsSavedToolEntry == true;

        RefreshTexts();
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        if (_disposed || IsRunning)
        {
            return;
        }

        IsRunning = true;
        SetFieldsLocked(true);
        ClearResult();

        // Created before the first await: Stop and a pack turned off cancel the run from the moment it is
        // running, including while the program is being compared.
        CancellationTokenSource cancellation = new();
        _runCancellation = cancellation;

        string? folder = null;
        try
        {
            if (!CheckAvailable() || !CheckSession() || ExpandValues() is not { } expansion)
            {
                return;
            }

            // The comparison resolves the program on disk, so it leaves the UI thread; what it needs is read
            // here and what it answers is applied here.
            IReadOnlyList<string> allowedFolders = _services.AllowedFolders();
            RecipeProgramComparison comparison = await Task.Run(
                () => _services.Resolver.CompareWithStored(_recipe.Program, allowedFolders, _storedProgramPath)).ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            // The latched flag, not the store again: one read of the store per run. Checked before
            // cancellation so a replacement during comparison reports the stale reason rather than
            // generic cancellation after ApplyRecipesChanged cancelled the token.
            if (IsStale)
            {
                SetGeneralError(() => T("RecipeStaleMessage"));
                return;
            }

            if (cancellation.IsCancellationRequested)
            {
                Present(new RecipeRunResult(RecipeRunStatus.Cancelled, null, string.Empty, string.Empty, false, null, RecipeRunRefusal.None));
                return;
            }

            if (!CheckState() || !CheckProgram(comparison))
            {
                return;
            }

            folder = CreateWorkFolder();
            if (folder is null)
            {
                return;
            }

            Task<RecipeRunResult> runnerTask;
            lock (_runnerGate)
            {
                // Disposed first: the program is not started, and the folder is released by the finally below.
                if (_disposed)
                {
                    return;
                }

                _workFolder = folder;
                runnerTask = _services.Runner.RunAsync(
                    _recipe,
                    _storedProgramPath,
                    expansion.Arguments,
                    folder,
                    cancellation.Token);
                _runnerTask = runnerTask;
            }

            _programStarted = true;
            _stoppingBeforeStart = false;

            RecipeRunResult result = await runnerTask.ConfigureAwait(true);
            if (!_disposed)
            {
                Present(result);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The runner reports every expected failure as data; this is a defect, and only its type is logged.
            FileLogger.Warn($"[Recipes] A run of '{_recipe.Id}' failed unexpectedly ({ex.GetType().Name})");
            if (!_disposed)
            {
                SetGeneralError(() => T("RecipeRunUnexpected"));
            }
        }
        finally
        {
            ReleaseRun(folder);
            if (!_disposed)
            {
                _programStarted = false;
                _stoppingBeforeStart = false;
                SetFieldsLocked(false);
                IsRunning = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        CancelRun();
        if (!_disposed && IsRunning && !_programStarted)
        {
            _stoppingBeforeStart = true;
            StatusText = T("RecipeStatusStopping");
        }
    }

    private bool CanRun() => !_disposed && !IsRunning && !IsStale;

    private bool CanStop() => !_disposed && IsRunning;

    /// <summary>
    /// Cancels a run under way and waits, within a bound, for the program to be killed, then removes
    /// the working folder. What the closing of the tab calls.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Availability.Changed -= OnAvailabilityChanged;
        _services.Versions.Changed -= OnRecipesChanged;
        if (_localizer is not null)
        {
            _localizer.LocaleChanged -= OnLocaleChanged;
        }

        CancelRun();

        // After this point no run can start a runner (the flag is set), and one that is starting has published
        // its task: the lock waits for the start of the runner, not for the run.
        Task? runnerTask;
        lock (_runnerGate)
        {
            runnerTask = _runnerTask;
        }

        try
        {
            // The runner never needs this thread to finish, so waiting here cannot deadlock.
            runnerTask?.Wait(TimeSpan.FromMilliseconds(RecipeLimits.KillWaitMilliseconds + RecipeLimits.DrainGraceMilliseconds));
        }
        catch (AggregateException)
        {
            // A failed run has nothing left to wait for.
        }

        string? leftOver;
        lock (_runnerGate)
        {
            leftOver = _workFolder;
            _workFolder = null;
        }

        if (leftOver is not null)
        {
            _services.WorkFolders.Delete(leftOver);
        }

        GC.SuppressFinalize(this);
    }

    private void CancelRun()
    {
        // Read once: the run can release its token on another thread while this one cancels it.
        CancellationTokenSource? source = _runCancellation;
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run already ended and released its token.
        }
    }

    private void ReleaseRun(string? folder)
    {
        if (folder is not null)
        {
            _services.WorkFolders.Delete(folder);
        }

        lock (_runnerGate)
        {
            _workFolder = null;
            _runnerTask = null;
        }

        _runCancellation?.Dispose();
        _runCancellation = null;
    }

    // Turning the pack off takes the recipe tools out of the registry, so the id is unknown for that
    // reason too: the pack, not the recipe, is what to name when it is the cause.
    private ToolAvailabilityState CurrentState()
    {
        ToolAvailabilityState state = _services.Availability.GetState(_toolId);
        if (state != ToolAvailabilityState.Unknown)
        {
            return state;
        }

        if (_services.Availability.IsPackForbiddenByPolicy(ToolPack.Recipes))
        {
            return ToolAvailabilityState.ForbiddenByPolicy;
        }

        return _services.Availability.IsPackEnabled(ToolPack.Recipes) ? state : ToolAvailabilityState.DisabledByUser;
    }

    // The availability service raises its event on a pool thread; cancelling a token is safe from any thread.
    private void OnAvailabilityChanged()
    {
        if (!_disposed && IsRunning && CurrentState() != ToolAvailabilityState.Available)
        {
            FileLogger.Info($"[Recipes] The run of '{_recipe.Id}' was cancelled: the tool is no longer available");
            CancelRun();
        }
    }

    private void OnRecipesChanged()
    {
        if (_disposed)
        {
            return;
        }

        if (_services.UiDispatcher is null || _services.UiDispatcher.CheckAccess())
        {
            ApplyRecipesChanged();
            return;
        }

        _ = _services.UiDispatcher.InvokeAsync(ApplyRecipesChanged);
    }

    private void ApplyRecipesChanged()
    {
        if (_disposed)
        {
            return;
        }

        if (CheckStale() && IsRunning)
        {
            FileLogger.Info($"[Recipes] The run of '{_recipe.Id}' was cancelled: the recipe changed or was removed");
            CancelRun();
        }
    }

    private bool CheckAvailable()
    {
        if (CheckStale())
        {
            SetGeneralError(() => T("RecipeStaleMessage"));
            return false;
        }

        return CheckState();
    }

    // The tool must still be available; the message names the title the open tool shows, which is in the language of
    // the interface, not the name written in the file.
    private bool CheckState()
    {
        ToolAvailabilityState state = CurrentState();
        if (state == ToolAvailabilityState.Available)
        {
            return true;
        }

        SetGeneralError(() => ToolUnavailableException.IsRefusal(state)
            ? T(ToolUnavailableException.MessageKeyFor(state), Title)
            : T("RecipeRunToolRemoved"));
        return false;
    }

    private bool CheckSession()
    {
        bool missing = (_sessionUse.UsesHost && _sessionHost is null) || (_sessionUse.UsesPort && _sessionPort is null);
        if (missing)
        {
            SetGeneralError(() => T(_isSavedEntry ? SavedEntryRefusalKey() : "RecipeRunNoSession"));
        }

        return !missing;
    }

    // A saved entry never holds a port, so a recipe that needs one is only run from the Tools tab.
    private string SavedEntryRefusalKey()
        => _sessionUse.UsesPort && _sessionPort is null ? "RecipeSessionEntryNeedsPort" : "RecipeSessionEntryNoHost";

    private RecipeExpansion? ExpandValues()
    {
        Dictionary<string, string?> values = new(StringComparer.Ordinal);
        foreach (RecipeFieldViewModel field in _fields)
        {
            field.ClearError();
            values[field.Name] = field.Value;
        }

        RecipeExpansion expansion = RecipeExpander.Expand(
            _recipe,
            values,
            _sessionUse.UsesHost ? _sessionHost : null,
            _sessionUse.UsesPort ? _sessionPort?.ToString(CultureInfo.InvariantCulture) : null);
        if (expansion.Succeeded)
        {
            return expansion;
        }

        ShowRefusals(expansion.Refusals);
        return null;
    }

    private void ShowRefusals(IReadOnlyList<RecipeRefusal> refusals)
    {
        foreach (RecipeRefusal refusal in refusals)
        {
            RecipeFieldViewModel? field = _fields.FirstOrDefault(
                candidate => string.Equals(candidate.Name, refusal.Subject, StringComparison.Ordinal));
            string Words() => RecipeRunText.Describe(Localizer, refusal.Reason, field?.Input);

            if (field is not null)
            {
                if (!field.HasError)
                {
                    field.SetError(Words);
                }
            }
            else if (!HasGeneralError)
            {
                bool session = refusal.Subject is RecipeFormat.HostPlaceholder or RecipeFormat.PortPlaceholder;
                SetGeneralError(() => T(session ? "RecipeRunSessionValueRefused" : "RecipeRunValuesRefused", Words()));
            }
        }
    }

    private bool CheckProgram(RecipeProgramComparison comparison)
    {
        if (comparison == RecipeProgramComparison.Same)
        {
            return true;
        }

        SetGeneralError(() => RecipeRunText.Describe(Localizer, comparison, _storedProgramPath));
        return false;
    }

    private string? CreateWorkFolder()
    {
        try
        {
            return _services.WorkFolders.Create();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLogger.Warn($"[Recipes] The working folder of '{_recipe.Id}' could not be created ({ex.GetType().Name})");
            SetGeneralError(() => T("RecipeRunWorkFolderFailed"));
            return null;
        }
    }

    private void ClearResult()
    {
        _lastResult = null;
        _programStarted = false;
        _stoppingBeforeStart = false;
        ClearGeneralError();
        StatusText = string.Empty;
        IsStatusFailure = false;
        TruncationText = string.Empty;
        OutputText = string.Empty;
        OutputTable = null;
        RowCountText = string.Empty;
        ErrorOutputText = string.Empty;
        CopyText = string.Empty;
        foreach (RecipeFieldViewModel field in _fields)
        {
            field.ClearError();
        }
    }

    private void Present(RecipeRunResult result)
    {
        _lastResult = result;
        _stoppingBeforeStart = false;
        FileLogger.Info($"[Recipes] Run of '{_recipe.Id}' ended: {result.Status}");
        if (result.JobUnavailable)
        {
            FileLogger.Warn($"[Recipes] The run of '{_recipe.Id}' was not placed in a job object: only an interrupted run ends the processes it started");
        }

        StatusText = RecipeRunText.Describe(Localizer, result, _recipe.TimeoutSeconds);
        IsStatusFailure = !result.IsSuccess;
        TruncationText = DescribeTruncation(result);
        ErrorOutputText = result.ErrorOutput.TrimEnd();

        TabularOutput? tabular = _recipe.Output switch
        {
            RecipeOutputFormat.Csv => TabularOutput.FromCsv(result.Output, _recipe.CsvSeparator),
            RecipeOutputFormat.Json => TabularOutput.FromJson(result.Output),
            _ => null,
        };

        if (tabular?.Table is { } table)
        {
            OutputTable = table;
            OutputText = string.Empty;
            RowCountText = DescribeRowCount(table);
            CopyText = TabularOutput.ToTabSeparated(table);
            return;
        }

        OutputTable = null;
        OutputText = (tabular?.Text ?? result.Output).TrimEnd();
        RowCountText = string.Empty;
        CopyText = OutputText;
    }

    private void SetFieldsLocked(bool locked)
    {
        foreach (RecipeFieldViewModel field in _fields)
        {
            field.IsLocked = locked;
        }
    }

    private void OnLocaleChanged(string locale)
    {
        // The localizer raises the change on the thread that finished loading the language file, and
        // the texts are bound, so they are set on the UI thread.
        if (_services.UiDispatcher is null)
        {
            RefreshTexts();
            return;
        }

        _services.UiDispatcher.Invoke(RefreshTexts);
    }

    private void SetGeneralError(Func<string> wording)
    {
        _generalErrorWording = wording;
        GeneralError = wording();
    }

    private void ClearGeneralError()
    {
        _generalErrorWording = null;
        GeneralError = string.Empty;
    }

    private string DescribeRowCount(DataTable table)
        => Localizer.FormatCount(table.Rows.Count, "RecipeOutputRowsOne", "RecipeOutputRows", table.Rows.Count);

    private string DescribeTruncation(RecipeRunResult result)
        => result.Truncated ? T("RecipeOutputTruncated") : string.Empty;

    private void RefreshTexts()
    {
        // A change queued on the dispatcher can run after the tab was closed.
        if (_disposed)
        {
            return;
        }

        LocalizationManager localizer = Localizer;
        RecipeTexts texts = RecipeToolText.Resolve(_recipe, localizer.CurrentLocale);

        Title = texts.Name;
        Description = texts.Description;
        Provenance = RecipeToolText.Provenance(_recipe.Author, localizer.GetString);
        foreach (RecipeFieldViewModel field in _fields)
        {
            field.Label = texts.FieldLabels.TryGetValue(field.Name, out string? label) ? label : field.Input.Label;
            field.Hint = texts.FieldHints.TryGetValue(field.Name, out string? hint) ? hint : string.Empty;
        }

        if (_generalErrorWording is { } generalError)
        {
            GeneralError = generalError();
        }

        foreach (RecipeFieldViewModel field in _fields)
        {
            field.RefreshErrorText();
        }

        SessionTargetText = DescribeSessionTarget();
        OnPropertyChanged(nameof(StaleText));
        if (OutputTable is { } table)
        {
            RowCountText = DescribeRowCount(table);
        }

        if (_lastResult is { } result)
        {
            StatusText = RecipeRunText.Describe(localizer, result, _recipe.TimeoutSeconds);
            TruncationText = DescribeTruncation(result);
        }
        else if (_stoppingBeforeStart)
        {
            StatusText = T("RecipeStatusStopping");
        }
    }

    private string DescribeSessionTarget()
    {
        if (!_sessionUse.UsesSession)
        {
            return string.Empty;
        }

        bool hostMissing = _sessionUse.UsesHost && _sessionHost is null;
        bool portMissing = _sessionUse.UsesPort && _sessionPort is null;
        if (hostMissing || portMissing)
        {
            return T(_isSavedEntry ? SavedEntryRefusalKey() : "RecipeSessionTargetNone");
        }

        string? port = _sessionPort?.ToString(CultureInfo.InvariantCulture);
        if (_sessionUse is { UsesHost: true, UsesPort: true })
        {
            return T("RecipeSessionTargetHostPort", _sessionHost!, port!);
        }

        return _sessionUse.UsesHost
            ? T("RecipeSessionTargetHost", _sessionHost!)
            : T("RecipeSessionTargetPort", port!);
    }

    // The tests of a view model run without an application localizer: an empty one answers every key with itself.
    private LocalizationManager Localizer => _localizer ??= new LocalizationManager();

    private string T(string key, params object[] arguments)
        => arguments.Length == 0 ? Localizer[key] : Localizer.Format(key, arguments);
}
