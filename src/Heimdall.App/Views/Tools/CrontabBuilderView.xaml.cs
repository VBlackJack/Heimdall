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

using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Heimdall.Core.CronJob;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;

namespace Heimdall.App.Views.Tools;

/// <summary>
/// Visual cron expression builder with bidirectional editing and human-readable preview.
/// Supports standard 5-field cron format (minute, hour, day-of-month, month, day-of-week).
/// </summary>
public partial class CrontabBuilderView : UserControl, IToolView
{
    private LocalizationManager? _localizer;
    private bool _initialized;
    private bool _updatingFromCode;
    private LocalizedText? _validationError;

    // The list entries whose label is translated, each with the way to build it.
    private readonly List<(ComboBoxItem Item, Func<string> Label)> _translatedItems = [];

    private const int NextRunsCount = 5;
    private const int CronFieldCount = 5;
    private const int MinMinute = 0;
    private const int MaxMinute = 59;
    private const int MinHour = 0;
    private const int MaxHour = 23;
    private const int MinDayOfMonth = 1;
    private const int MaxDayOfMonth = 31;
    private const int MinMonth = 1;
    private const int MaxMonth = 12;
    private const int MinDayOfWeek = 0;
    private const int MaxDayOfWeek = 7;
    private const int SundayAlias = 7;
    private const int SundayIndex = 0;

    public CrontabBuilderView()
    {
        InitializeComponent();
        TxtManualInput.KeyDown += OnManualInputKeyDown;
    }

    /// <summary>
    /// Initializes the view with optional context and localizer.
    /// </summary>
    public void Initialize(ToolContext? context, LocalizationManager? localizer)
    {
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        _localizer = localizer;
        if (_localizer is not null) _localizer.LocaleChanged += OnLocaleChanged;
        ApplyLocalization();
        PopulateComboBoxes();

        _initialized = true;

        if (!string.IsNullOrWhiteSpace(context?.Argument)
            && TryParseCron(context.Argument.Trim(), out var fields))
        {
            ApplyCronExpression(context.Argument.Trim(), fields);
        }
        else
        {
            // Default: every minute
            _updatingFromCode = true;
            try
            {
                CmbMinute.SelectedIndex = 0;
                CmbHour.SelectedIndex = 0;
                CmbDayOfMonth.SelectedIndex = 0;
                CmbMonth.SelectedIndex = 0;
                CmbDayOfWeek.SelectedIndex = 0;
                UpdateFromSelectors();
            }
            finally
            {
                _updatingFromCode = false;
            }
        }

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            TxtManualInput.Focus();
            TxtManualInput.SelectAll();
        });
    }

    private void ApplyCronExpression(string expression, string[] fields)
    {
        _updatingFromCode = true;
        try
        {
            ApplyCronToSelectors(fields);
            TxtCronExpression.Text = expression;
            TxtManualInput.Text = expression;
            TxtDescription.Text = DescribeCron(fields);
            NextRunsList.ItemsSource = CronScheduleCalculator.CalculateNextRuns(fields, NextRunsCount, DateTime.Now);
            TxtValidationError.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _updatingFromCode = false;
        }
    }

    private void OnManualInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !_initialized || _updatingFromCode) return;

        var text = TxtManualInput.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        if (!TryParseCron(text, out var fields)) return;

        ApplyCronExpression(text, fields);
    }

    private void ApplyLocalization()
    {
        HeaderTitle.Text = L("ToolCronTitle");
        LblPresets.Text = L("ToolCronPresetsLabel");
        LblMinute.Text = L("ToolCronMinute");
        LblHour.Text = L("ToolCronHour");
        LblDayOfMonth.Text = L("ToolCronDayOfMonth");
        LblMonth.Text = L("ToolCronMonth");
        LblDayOfWeek.Text = L("ToolCronDayOfWeek");
        BtnCopy.Content = L("ToolCronBtnCopy");
        LblManualEdit.Text = L("ToolCronManualEdit");
        TxtManualInput.Tag = L("ToolCrontabExprPlaceholder");
        LblNextRuns.Text = L("ToolCronNextRuns");

        BtnPresetEveryMin.Content = L("ToolCronPresetEveryMin");
        BtnPresetEveryHour.Content = L("ToolCronPresetEveryHour");
        BtnPresetDailyMidnight.Content = L("ToolCronPresetDailyMidnight");
        BtnPresetWeekdays9am.Content = L("ToolCronPresetWeekdays9am");
        BtnPresetWeeklySunday.Content = L("ToolCronPresetWeeklySunday");
        BtnPresetMonthly1st.Content = L("ToolCronPresetMonthly1st");

        AutomationProperties.SetName(BtnCopy, L("ToolCronBtnCopy"));
        AutomationProperties.SetName(TxtManualInput, L("ToolCronManualEdit"));
        AutomationProperties.SetName(TxtCronExpression, L("ToolCronExpression"));
        AutomationProperties.SetName(CmbMinute, L("ToolCronMinute"));
        AutomationProperties.SetName(CmbHour, L("ToolCronHour"));
        AutomationProperties.SetName(CmbDayOfMonth, L("ToolCronDayOfMonth"));
        AutomationProperties.SetName(CmbMonth, L("ToolCronMonth"));
        AutomationProperties.SetName(CmbDayOfWeek, L("ToolCronDayOfWeek"));

        AutomationProperties.SetName(BtnPresetEveryMin, L("ToolCronPresetEveryMin"));
        AutomationProperties.SetName(BtnPresetEveryHour, L("ToolCronPresetEveryHour"));
        AutomationProperties.SetName(BtnPresetDailyMidnight, L("ToolCronPresetDailyMidnight"));
        AutomationProperties.SetName(BtnPresetWeekdays9am, L("ToolCronPresetWeekdays9am"));
        AutomationProperties.SetName(BtnPresetWeeklySunday, L("ToolCronPresetWeeklySunday"));
        AutomationProperties.SetName(BtnPresetMonthly1st, L("ToolCronPresetMonthly1st"));

        BtnCopy.ToolTip = L("ToolBtnCopyToClipboard");

        BtnHelp.ToolTip = L("ToolHelpTooltip");
        System.Windows.Automation.AutomationProperties.SetName(BtnHelp, L("ToolHelpTooltip"));
        System.Windows.Automation.AutomationProperties.SetName(BtnCloseHelp, L("BtnClose"));
    }

    private void PopulateComboBoxes()
    {
        _translatedItems.Clear();

        // Minute options
        var minuteItems = new List<ComboBoxItem>
        {
            MakeTranslatedItem(() => L("ToolCronEveryMinute"), "*"),
            MakeTranslatedItem(() => L("ToolCronEvery5Min"), "*/5"),
            MakeTranslatedItem(() => L("ToolCronEvery15Min"), "*/15"),
            MakeTranslatedItem(() => L("ToolCronEvery30Min"), "*/30"),
        };
        for (var i = 0; i < 60; i++)
        {
            minuteItems.Add(MakeItem(i.ToString(), i.ToString()));
        }
        FillList(CmbMinute, minuteItems);

        // Hour options
        var hourItems = new List<ComboBoxItem>
        {
            MakeTranslatedItem(() => L("ToolCronEveryHour"), "*"),
        };
        for (var i = 0; i < 24; i++)
        {
            hourItems.Add(MakeItem($"{i:D2}:00", i.ToString()));
        }
        FillList(CmbHour, hourItems);

        // Day of month options
        var domItems = new List<ComboBoxItem>
        {
            MakeTranslatedItem(() => L("ToolCronEveryDay"), "*"),
        };
        for (var i = 1; i <= 31; i++)
        {
            domItems.Add(MakeItem(i.ToString(), i.ToString()));
        }
        FillList(CmbDayOfMonth, domItems);

        // Month options
        var monthItems = new List<ComboBoxItem>
        {
            MakeTranslatedItem(() => L("ToolCronEveryMonth"), "*"),
        };
        string[] monthKeys = ["ToolCronMonJan", "ToolCronMonFeb", "ToolCronMonMar", "ToolCronMonApr", "ToolCronMonMay", "ToolCronMonJun", "ToolCronMonJul", "ToolCronMonAug", "ToolCronMonSep", "ToolCronMonOct", "ToolCronMonNov", "ToolCronMonDec"];
        for (var i = 1; i <= 12; i++)
        {
            int month = i;
            monthItems.Add(MakeTranslatedItem(() => $"{month} ({L(monthKeys[month - 1])})", month.ToString()));
        }
        FillList(CmbMonth, monthItems);

        // Day of week options
        var dowItems = new List<ComboBoxItem>
        {
            MakeTranslatedItem(() => L("ToolCronEveryDayOfWeek"), "*"),
        };
        string[] dayAbbrKeys = ["ToolCronDayAbbrSun", "ToolCronDayAbbrMon", "ToolCronDayAbbrTue", "ToolCronDayAbbrWed", "ToolCronDayAbbrThu", "ToolCronDayAbbrFri", "ToolCronDayAbbrSat"];
        for (var i = 0; i < 7; i++)
        {
            int day = i;
            dowItems.Add(MakeTranslatedItem(() => $"{L(dayAbbrKeys[day])} ({day})", day.ToString()));
        }
        FillList(CmbDayOfWeek, dowItems);
    }

    // Added one by one rather than bound as a source: an entry added this way knows its list
    // before it was ever opened, so that renaming the chosen one also rewrites the closed box.
    private static void FillList(System.Windows.Controls.ComboBox cmb, List<ComboBoxItem> entries)
    {
        cmb.Items.Clear();
        foreach (var entry in entries)
        {
            cmb.Items.Add(entry);
        }
    }

    private static ComboBoxItem MakeItem(string display, string value)
    {
        return new ComboBoxItem { Content = display, Tag = value };
    }

    private ComboBoxItem MakeTranslatedItem(Func<string> label, string value)
    {
        var item = MakeItem(label(), value);
        _translatedItems.Add((item, label));
        return item;
    }

    /// <summary>
    /// Writes every text again. The five choices and the expression stay: the list entries are
    /// renamed in place and the description is built from the expression that is shown.
    /// </summary>
    private void OnLocaleChanged(string _)
    {
        ApplyLocalization();

        foreach (var (item, label) in _translatedItems)
        {
            item.Content = label();
        }

        if (TryParseCron(TxtCronExpression.Text, out var fields))
        {
            TxtDescription.Text = DescribeCron(fields);
        }

        if (_validationError is not null)
        {
            TxtValidationError.Text = _validationError.Value;
        }

        if (HelpPanel.Visibility == Visibility.Visible)
        {
            TxtHelpContent.Text = L("ToolHelpCRONTAB").Replace("\\n", "\n");
        }
    }

    private void OnSelectorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _updatingFromCode) return;

        _updatingFromCode = true;
        try
        {
            UpdateFromSelectors();
        }
        finally
        {
            _updatingFromCode = false;
        }
    }

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string cronExpr) return;
        if (!TryParseCron(cronExpr, out var fields)) return;

        ApplyCronExpression(cronExpr, fields);
    }

    private void OnManualInputChanged(object sender, TextChangedEventArgs e)
    {
        if (!_initialized || _updatingFromCode) return;

        var text = TxtManualInput.Text.Trim();

        if (string.IsNullOrEmpty(text))
        {
            TxtValidationError.Visibility = Visibility.Collapsed;
            return;
        }

        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != CronFieldCount)
        {
            ShowValidationError(() => L("ToolCronValidationFieldCount"));
            TxtValidationError.Visibility = Visibility.Visible;
            return;
        }

        string[] fieldKeys = ["ToolCronMinute", "ToolCronHour", "ToolCronDayOfMonth", "ToolCronMonth", "ToolCronDayOfWeek"];
        (int Min, int Max)[] ranges =
        [
            (MinMinute, MaxMinute),
            (MinHour, MaxHour),
            (MinDayOfMonth, MaxDayOfMonth),
            (MinMonth, MaxMonth),
            (MinDayOfWeek, MaxDayOfWeek),
        ];

        for (var i = 0; i < parts.Length; i++)
        {
            if (CronScheduleCalculator.IsValidField(parts[i], i))
            {
                continue;
            }

            string fieldKey = fieldKeys[i];
            string part = parts[i];
            var (min, max) = ranges[i];
            ShowValidationError(HasOnlyNumericCronCharacters(part)
                ? () => string.Format(L("ToolCronValidationOutOfRange"), L(fieldKey), min, max)
                : () => string.Format(L("ToolCronValidationInvalidField"), L(fieldKey), part));
            TxtValidationError.Visibility = Visibility.Visible;
            return;
        }

        TxtValidationError.Visibility = Visibility.Collapsed;

        if (!TryParseCron(text, out var fields)) return;

        _updatingFromCode = true;
        try
        {
            ApplyCronToSelectors(fields);
            TxtCronExpression.Text = text;
            TxtDescription.Text = DescribeCron(fields);
            NextRunsList.ItemsSource = CronScheduleCalculator.CalculateNextRuns(fields, NextRunsCount, DateTime.Now);
        }
        finally
        {
            _updatingFromCode = false;
        }
    }

    private void ShowValidationError(Func<string> render)
    {
        _validationError = new LocalizedText(render);
        TxtValidationError.Text = _validationError.Value;
    }

    private void UpdateFromSelectors()
    {
        var minute = GetSelectedTag(CmbMinute) ?? "*";
        var hour = GetSelectedTag(CmbHour) ?? "*";
        var dom = GetSelectedTag(CmbDayOfMonth) ?? "*";
        var month = GetSelectedTag(CmbMonth) ?? "*";
        var dow = GetSelectedTag(CmbDayOfWeek) ?? "*";

        var cron = $"{minute} {hour} {dom} {month} {dow}";
        TxtCronExpression.Text = cron;
        TxtManualInput.Text = cron;

        var fields = new[] { minute, hour, dom, month, dow };
        TxtDescription.Text = DescribeCron(fields);
        NextRunsList.ItemsSource = CronScheduleCalculator.CalculateNextRuns(fields, NextRunsCount, DateTime.Now);
    }

    private static string? GetSelectedTag(System.Windows.Controls.ComboBox cmb)
    {
        return (cmb.SelectedItem as ComboBoxItem)?.Tag as string;
    }

    private void ApplyCronToSelectors(string[] fields)
    {
        SelectByTag(CmbMinute, fields[0]);
        SelectByTag(CmbHour, fields[1]);
        SelectByTag(CmbDayOfMonth, fields[2]);
        SelectByTag(CmbMonth, fields[3]);
        SelectByTag(CmbDayOfWeek, fields[4]);
    }

    private static void SelectByTag(System.Windows.Controls.ComboBox cmb, string value)
    {
        foreach (var item in cmb.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is string tag && tag == value)
            {
                cmb.SelectedItem = item;
                return;
            }
        }

        // If no exact match, select "every" (first item, which has tag "*")
        cmb.SelectedIndex = 0;
    }

    private static bool TryParseCron(string input, out string[] fields)
    {
        fields = [];
        var parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != CronFieldCount) return false;

        for (var i = 0; i < parts.Length; i++)
        {
            if (!CronScheduleCalculator.IsValidField(parts[i], i)) return false;
        }

        fields = parts;
        return true;
    }

    private static bool HasOnlyNumericCronCharacters(string field)
    {
        foreach (var c in field)
        {
            if (!char.IsDigit(c) && c != '*' && c != '/' && c != '-' && c != ',')
            {
                return false;
            }
        }

        return field.Length > 0;
    }

    private string DescribeCron(string[] fields)
    {
        var minute = fields[0];
        var hour = fields[1];
        var dom = fields[2];
        var month = fields[3];
        var dow = fields[4];

        // Common patterns
        if (minute == "*" && hour == "*" && dom == "*" && month == "*" && dow == "*")
            return L("ToolCronDescEveryMinute");

        if (minute == "0" && hour == "*" && dom == "*" && month == "*" && dow == "*")
            return L("ToolCronDescEveryHour");

        if (minute == "0" && hour == "0" && dom == "*" && month == "*" && dow == "*")
            return L("ToolCronDescEveryDay");

        if (minute.StartsWith("*/", StringComparison.Ordinal) && hour == "*" && dom == "*" && month == "*" && dow == "*")
        {
            var interval = minute[2..];
            return DescribeEveryNMin(_localizer, interval);
        }

        // Specific time
        if (int.TryParse(minute, out var m) && int.TryParse(hour, out var h) && dom == "*" && month == "*" && dow == "*")
            return string.Format(L("ToolCronDescDailyAt"), $"{h:D2}:{m:D2}");

        if (int.TryParse(minute, out m) && int.TryParse(hour, out h) && dom == "*" && month == "*" && dow != "*")
        {
            var dayName = GetDayName(dow);
            return string.Format(L("ToolCronDescWeeklyAt"), dayName, $"{h:D2}:{m:D2}");
        }

        if (int.TryParse(minute, out m) && int.TryParse(hour, out h) && int.TryParse(dom, out var d) && month == "*" && dow == "*")
            return string.Format(L("ToolCronDescMonthlyAt"), d, $"{h:D2}:{m:D2}");

        return string.Format(L("ToolCronDescCustom"), string.Join(" ", fields));
    }

    private string GetDayName(string field)
    {
        string[] keys = ["ToolCronDaySunday", "ToolCronDayMonday", "ToolCronDayTuesday", "ToolCronDayWednesday", "ToolCronDayThursday", "ToolCronDayFriday", "ToolCronDaySaturday"];
        if (int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var idx))
        {
            if (idx == SundayAlias)
                return L(keys[SundayIndex]);
            if (idx >= MinDayOfWeek && idx < keys.Length)
                return L(keys[idx]);
        }
        return field;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(TxtCronExpression.Text))
        {
            try { Clipboard.SetText(TxtCronExpression.Text); }
            catch (System.Runtime.InteropServices.ExternalException) { return; }
            CopyFeedbackHelper.ShowCopyFeedback(sender as Button);
        }
    }

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        if (HelpPanel.Visibility == Visibility.Visible)
        {
            HelpPanel.Visibility = Visibility.Collapsed;
            return;
        }
        TxtHelpContent.Text = L("ToolHelpCRONTAB").Replace("\\n", "\n");
        HelpPanel.Visibility = Visibility.Visible;
    }

    private void OnCloseHelpClick(object sender, RoutedEventArgs e)
    {
        HelpPanel.Visibility = Visibility.Collapsed;
    }

    private string L(string key) => _localizer?[key] ?? key;

    /// <summary>The description of a "every N minutes" schedule, worded by its interval.</summary>
    internal static string DescribeEveryNMin(LocalizationManager? localizer, string interval)
    {
        var key = int.TryParse(interval, out var minutes) && minutes == 1
            ? "ToolCronDescEveryMinute"
            : "ToolCronDescEveryNMin";
        return localizer is null ? key : localizer.Format(key, interval);
    }

    public void Dispose()
    {
        if (_localizer is not null) _localizer.LocaleChanged -= OnLocaleChanged;
        TxtManualInput.KeyDown -= OnManualInputKeyDown;
        GC.SuppressFinalize(this);
    }
}
