using Autodesk.Navisworks.Api;
using ClashManager.Helpers;
using ClashManager.Logging;
using ClashManager.Models;
using ClashManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.Forms.MessageBox;
using NavisApplication = Autodesk.Navisworks.Api.Application;


namespace ClashManager.View
{
    public sealed partial class MainUserControl
    {
        public ObservableCollection<ConditionModel> Conditions { get; } = new ObservableCollection<ConditionModel>();


        private bool isLoadingSearchProperties;
        public bool IsLoadingSearchProperties
        {
            get => isLoadingSearchProperties;
            private set
            {
                if (isLoadingSearchProperties != value)
                {
                    isLoadingSearchProperties = value;
                    OnPropertyChanged(nameof(IsLoadingSearchProperties));
                }
            }
        }


        private Dictionary<string, DataProperty> propertiesByName = new Dictionary<string, DataProperty>();
        private PropertyLabelConverter propertyLabels;
        private ObservableCollection<DataProperty> propertyDataCollection = new ObservableCollection<DataProperty>();
        public ObservableCollection<DataProperty> PropertyDataCollection
        {
            get => propertyDataCollection;
            set
            {
                if (propertyDataCollection != value)
                {
                    propertyDataCollection = value;
                    if (value.Count > 0 && Conditions.Count == 0) Conditions.Add(new ConditionModel());
                    propertiesByName = value.ToDictionary(item => item.Name);
                    propertyLabels.AmbiguousDisplayNames = NavisSearchHelper.GetAmbiguousDisplayNames(value);
                    OnPropertyChanged(nameof(PropertyDataCollection));
                    // The formula shows display names, which come with the properties.
                    UpdateSearchFormula();
                    LogManager.Debug(nameof(MainUserControl), $"PropertyDataCollection count: {propertyDataCollection.Count}");
                }
            }
        }


        // Another set of models: its properties and values are not the old ones.
        private void ResetSearch()
        {
            CancelSearchPropertiesLoad();
            searchPropertiesDirty = true;
            valueSuggestionCache.Clear();
            DiscardValueScans();
            valueBoxAwaitingProperties = null;
            SearchStatus.ClearValue(TextBlock.TextProperty);
            PropertyDataCollection = new ObservableCollection<DataProperty>();
            StartSearchPropertiesLoad();
        }


        private bool searchPropertiesDirty = true;
        private const int MaxValueSuggestions = 2000;
        private const int MaxCachedValueLists = 200;
        private const int MaxShownSuggestions = 200;
        // Distinct model values per property; dropped whenever the model set changes.
        private readonly Dictionary<string, List<string>> valueSuggestionCache = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private bool updatingSuggestions;
        // At most one value scan runs; the boxes that asked for its list are filled when it finishes.
        // One superseded scan is kept unfinished: the arrow and typing ask for different lists and often alternate.
        private readonly ParkingSlot<ValueScanJob> parkedValueScan = new ParkingSlot<ValueScanJob>();
        private ValueScanJob valueScan;
        // A value box that asked for suggestions before its property was loaded.
        private ComboBox valueBoxAwaitingProperties;
        private bool conditionsLoaded;
        private NavisSearchHelper.PropertyScanSession propertyScanSession;
        private int searchPropertiesLoadVersion;


        private void EnsureConditionsLoaded()
        {
            if (conditionsLoaded)
            {
                return;
            }

            conditionsLoaded = true;
            try
            {
                var presets = SearchPreset.Load(NavisSearchHelper.ReservedNames(activeDocument));
                PresetList.ItemsSource = presets;
                if (File.Exists(SearchPreset.FilePath))
                {
                    if (presets.Count > 0) PresetList.SelectedIndex = 0;
                    return;
                }

                List<ConditionModel> saved = XmlHelper.DeserializeFromFile<ConditionModel>(conditionDataPath)
                    .Where(model => model.IsValidCondition()).ToList();
                // Files saved before AND/OR support have no OrWithPrevious element: their rows were alternatives to each other.
                bool legacy = saved.Count > 0 && !File.ReadAllText(conditionDataPath).Contains(nameof(ConditionModel.OrWithPrevious));
                foreach (ConditionModel model in saved)
                {
                    model.OrWithPrevious |= legacy;
                    Conditions.Add(model);
                }
            }
            catch (Exception ex)
            {
                // Unreadable saved conditions are reported once and never block the search tab.
                ShowCommandError("Сохранённые условия", ex);
            }
        }


        private void PauseSearchPropertiesLoad()
        {
            searchPropertiesLoadVersion++;
            IsLoadingSearchProperties = false;
        }


        private void CancelSearchPropertiesLoad()
        {
            searchPropertiesLoadVersion++;
            propertyScanSession?.Dispose();
            propertyScanSession = null;
            IsLoadingSearchProperties = false;
        }


        private void StartSearchPropertiesLoad()
        {
            // Callers also refresh from other tabs: nothing of the search tab is loaded until it is opened.
            if (SearchTab?.IsSelected != true)
            {
                return;
            }

            EnsureConditionsLoaded();
            if (!searchPropertiesDirty || operations.IsBusy)
            {
                return;
            }

            Document targetDocument = activeDocument;
            if (targetDocument == null || targetDocument.IsDisposed || targetDocument.IsClear || targetDocument.Models.Count == 0)
            {
                CancelSearchPropertiesLoad();
                PropertyDataCollection = new ObservableCollection<DataProperty>();
                searchPropertiesDirty = false;
                return;
            }

            if (propertyScanSession == null)
            {
                propertyScanSession = NavisSearchHelper.CreatePropertyScan(targetDocument);
            }

            int version = ++searchPropertiesLoadVersion;
            IsLoadingSearchProperties = true;
            Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => ContinueSearchPropertiesLoad(targetDocument, version)));
        }


        private void ContinueSearchPropertiesLoad(Document targetDocument, int version)
        {
            if (version != searchPropertiesLoadVersion || propertyScanSession == null)
            {
                return;
            }

            if (operations.IsBusy || SearchTab?.IsSelected != true)
            {
                PauseSearchPropertiesLoad();
                return;
            }

            if (!ReferenceEquals(targetDocument, activeDocument) || targetDocument.IsDisposed || targetDocument.IsClear)
            {
                CancelSearchPropertiesLoad();
                return;
            }

            try
            {
                if (!propertyScanSession.Step(35))
                {
                    Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => ContinueSearchPropertiesLoad(targetDocument, version)));
                    return;
                }

                CompleteSearchPropertiesLoad();

                ComboBox awaiting = valueBoxAwaitingProperties;
                valueBoxAwaitingProperties = null;
                if (awaiting?.IsKeyboardFocusWithin == true)
                {
                    ShowValueSuggestions(awaiting, true);
                }
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainUserControl), "Failed to load search properties.", ex);
                CancelSearchPropertiesLoad();
            }
        }


        private void CompleteSearchPropertiesLoad()
        {
            PropertyDataCollection = propertyScanSession.BuildResult();
            CancelSearchPropertiesLoad();
            searchPropertiesDirty = false;
            // Only the postponed-search message: a result count stays.
            if (SearchStatus.Text == PropertiesLoadingMessage) SearchStatus.ClearValue(TextBlock.TextProperty);
        }


        private const string PropertiesLoadingMessage = "Свойства модели ещё загружаются. Повторите через несколько секунд.";


        // A property the model lacks would otherwise be searched for through the whole model on the UI thread.
        private const int MaxSyncPropertyScanMs = 2000;


        // Properties for a search over `Conditions`, or null (with the status set) while they are still loading. An
        // unfinished load is scanned only until their properties turn up; the caller restarts it for the rest.
        private Dictionary<string, DataProperty> TryGetSearchProperties()
        {
            EnsureConditionsLoaded();
            if (!searchPropertiesDirty)
            {
                return propertiesByName;
            }

            if (propertyScanSession == null)
            {
                propertyScanSession = NavisSearchHelper.CreatePropertyScan(activeDocument);
            }

            try
            {
                List<string> required = Conditions.Select(row => row.SelectedDataPropertyName).ToList();
                if (!propertyScanSession.Step(MaxSyncPropertyScanMs, required))
                {
                    if (NavisSearchHelper.HasProperties(propertyScanSession.Found, required))
                    {
                        return propertyScanSession.Found;
                    }

                    LogManager.Info(nameof(MainUserControl), "Search postponed: condition properties are still loading.");
                    SearchStatus.Text = PropertiesLoadingMessage;
                    return null;
                }

                CompleteSearchPropertiesLoad();
            }
            catch
            {
                CancelSearchPropertiesLoad();
                throw;
            }

            return propertiesByName;
        }


        #region SearchConditionCommands

        private void AddCondition_Click(object sender, RoutedEventArgs args)
        {
            if (PropertyDataCollection.Count > 0)
            {
                Conditions.Add(new ConditionModel());
            }
            else
            {
                LogManager.Warn(nameof(MainUserControl),
                    $"Add condition ignored: no properties loaded (dirty={searchPropertiesDirty}, loading={IsLoadingSearchProperties}).");
            }
        }


        // WPF can replace the editor text and select it all when the list changes.
        private void UpdateSuggestions(ComboBox box, Action<string> update, bool openDropDown)
        {
            if (updatingSuggestions) return;
            updatingSuggestions = true;
            try
            {
                var editor = box.Template?.FindName("PART_EditableTextBox", box) as System.Windows.Controls.TextBox;
                string text = editor?.Text ?? box.Text ?? string.Empty;
                int caret = editor?.SelectionStart ?? text.Length;
                int length = editor?.SelectionLength ?? 0;
                update(text);
                box.SetCurrentValue(ComboBox.TextProperty, text);
                if (openDropDown || !box.HasItems)
                    box.IsDropDownOpen = box.HasItems;
                editor?.Select(caret, length);
            }
            finally
            {
                updatingSuggestions = false;
            }
        }

        private void SearchPropertyTextChanged(object sender, TextChangedEventArgs args)
        {
            var box = (ComboBox)sender;
            if (updatingSuggestions || !(box.ItemsSource is ListCollectionView view)
                || !(args.OriginalSource is System.Windows.Controls.TextBox editor) || !editor.IsKeyboardFocused)
                return;

            if (box.SelectedItem is DataProperty selected && selected.DisplayName == editor.Text)
                return;

            UpdateSuggestions(box, text =>
            {
                box.SetCurrentValue(ComboBox.SelectedIndexProperty, -1);
                string query = text.Trim();
                view.Filter = item =>
                {
                    var property = (DataProperty)item;
                    return property.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                        || property.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                };
            }, true);
        }

        private void SearchPropertyLostFocus(object sender, KeyboardFocusChangedEventArgs args)
        {
            var box = (ComboBox)sender;
            if (!box.IsKeyboardFocusWithin && !box.IsDropDownOpen)
                ResetPropertyFilter(box);
        }

        private void SearchPropertyClosed(object sender, EventArgs args)
        {
            var box = (ComboBox)sender;
            if (box.HasItems || !box.IsKeyboardFocusWithin)
                ResetPropertyFilter(box);
        }

        private void ResetPropertyFilter(ComboBox box)
        {
            if (updatingSuggestions || !(box.ItemsSource is ListCollectionView view) || view.Filter == null)
                return;

            updatingSuggestions = true;
            try
            {
                view.Filter = null;
                box.GetBindingExpression(ComboBox.SelectedValueProperty)?.UpdateTarget();
                box.Text = (box.SelectedItem as DataProperty)?.DisplayName ?? string.Empty;
            }
            finally
            {
                updatingSuggestions = false;
            }
        }

        private void SearchDataPropertyChanged(object sender, SelectionChangedEventArgs args)
        {
            if (sender is ComboBox comboBox && comboBox.SelectedItem is DataProperty dataProperty)
            {
                if (comboBox.DataContext is ConditionModel condition)
                {
                    condition.SelectedDataPropertyName = dataProperty.Name;
                    List<SearchConditionComparison> comparisons = NavisSearchHelper.GetComparisons(dataProperty.Value);
                    if (!comparisons.Contains(condition.SearchConditionComparison))
                    {
                        condition.SearchConditionComparison = SearchConditionComparison.None;
                    }

                    condition.SearchConditionComparisonList = comparisons;
                }
            }
        }


        private void SearchComparisonChanged(object sender, SelectionChangedEventArgs args)
        {
            if (sender is ComboBox comboBox
                && comboBox.SelectedItem is SearchConditionComparison comparison
                && comboBox.DataContext is ConditionModel condition
                && condition.SearchConditionComparison != comparison)
            {
                condition.SearchConditionComparison = comparison;
            }
        }


        // Values depend on what must hold together with this row, so the cache key carries it.
        private static string GetSuggestionKey(ConditionModel condition, ExpressionNode<ConditionModel> filter)
        {
            return filter == null ? condition.SelectedDataPropertyName : condition.SelectedDataPropertyName + "\u001f" +
                SearchExpression.Format(filter, row =>
                    $"{row.SelectedDataPropertyName}\u001e{row.SearchConditionComparison}\u001e{row.ConditionValue}");
        }


        // The cached values; while they are being scanned, the part published so far or null.
        private List<string> GetValueSuggestions(ComboBox waiter, ConditionModel condition)
        {
            string propertyName = condition.SelectedDataPropertyName;
            if (string.IsNullOrEmpty(propertyName) || operations.IsBusy
                || activeDocument == null || activeDocument.IsDisposed || activeDocument.IsClear)
            {
                return new List<string>();
            }

            ExpressionNode<ConditionModel> filter = GetBoxFilter(condition);
            string key = GetSuggestionKey(condition, filter);
            if (valueSuggestionCache.TryGetValue(key, out List<string> values))
            {
                if (valueScan == null) ShowValueColumnState(values);
                return values;
            }

            if (valueScan != null && valueScan.Key == key)
            {
                valueScan.Waiters.Add(waiter);
                return valueScan.Partial;
            }

            // The property scan may not have reached the property yet: nothing to cache then.
            propertiesByName.TryGetValue(propertyName, out DataProperty property);
            if (!NavisSearchHelper.SupportsSuggestions(property))
            {
                if (property == null && searchPropertiesDirty) valueBoxAwaitingProperties = waiter;
                return new List<string>();
            }

            ValueScanJob job = parkedValueScan.Take(key);
            if (job == null)
            {
                try
                {
                    job = new ValueScanJob(key,
                        new NavisSearchHelper.ValueScanSession(activeDocument, property, MaxValueSuggestions, filter, propertiesByName));
                }
                catch (Exception ex)
                {
                    // Suggestions are a convenience: a failed scan must not block typing the value by hand, and is retried next time.
                    LogManager.Error(nameof(MainUserControl), $"Failed to start value suggestions for '{propertyName}'.", ex);
                    return new List<string>();
                }
            }

            if (valueScan != null)
            {
                // Its boxes ask again if they still want that list.
                valueScan.Waiters.Clear();
                parkedValueScan.Park(valueScan.Key, valueScan);
            }

            valueScan = job;
            // A resumed scan already has values to show; a new one has none.
            job.Partial = job.Session.Count > 0 ? job.Session.Snapshot() : null;
            job.Waiters.Add(waiter);
            job.SincePublished.Restart();
            ValueColumn.Header = "Подбираю…";
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ContinueValueScan(job)));
            return job.Partial;
        }


        private void ContinueValueScan(ValueScanJob job)
        {
            if (job != valueScan)
            {
                return;
            }

            if (operations.IsBusy || activeDocument == null || activeDocument.IsDisposed || activeDocument.IsClear)
            {
                DiscardValueScans();
                return;
            }

            try
            {
                if (!job.Session.Step(35))
                {
                    if (SuggestionList.ShouldPublishPartial(job.Session.Count, job.Partial?.Count ?? 0, job.SincePublished.ElapsedMilliseconds))
                    {
                        job.Partial = job.Session.Snapshot();
                        job.SincePublished.Restart();
                        ShowScannedValues(job.Waiters.ToList(), job.Key, job.Partial, false);
                    }

                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ContinueValueScan(job)));
                    return;
                }

                List<ComboBox> waiters = job.Waiters.ToList();
                if (valueSuggestionCache.Count >= MaxCachedValueLists)
                {
                    valueSuggestionCache.Clear();
                }

                List<string> values = job.Session.BuildResult();
                valueSuggestionCache[job.Key] = values;
                CancelValueScan();
                ShowValueColumnState(values);
                ShowScannedValues(waiters, job.Key, values, true);
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(MainUserControl), $"Failed to load value suggestions for '{job.Session.PropertyName}'.", ex);
                CancelValueScan();
            }
        }


        // Fills the boxes waiting for `key` from a running (`finished` false) or completed scan.
        private void ShowScannedValues(List<ComboBox> waiters, string key, List<string> values, bool finished)
        {
            foreach (ComboBox waiter in waiters)
            {
                if (!waiter.IsLoaded || !(waiter.DataContext is ConditionModel condition))
                {
                    continue;
                }

                if (GetSuggestionKey(condition, GetBoxFilter(condition)) != key)
                {
                    // The row changed mid-scan. Only the box in use may start the next scan: two would keep cancelling each other.
                    if (finished && waiter.IsKeyboardFocusWithin) ShowValueSuggestions(waiter, waiter.IsDropDownOpen);
                }
                else if (waiter.ItemsSource is ObservableCollection<string> shown && shown.Count > 0)
                {
                    // Filtered by the typed query: after picking with the arrows the box text is the picked value.
                    UpdateSuggestions(waiter, text => SuggestionList.MergeSuggestions(shown,
                        SuggestionList.FilterSuggestions(values, condition.TypedQuery, GetShownLimit(condition))), false);
                }
                else
                {
                    ShowValueSuggestions(waiter, waiter.IsKeyboardFocusWithin);
                }
            }
        }


        private void ShowValueColumnState(List<string> values)
        {
            // The scan stops at the cap, so a value the user knows may be missing.
            ValueColumn.Header = values.Count >= MaxValueSuggestions ? "Значение (не все)" : "Значение";
        }


        // Both scans read the current model: neither survives its change.
        private void DiscardValueScans()
        {
            parkedValueScan.Dispose();
            CancelValueScan();
        }


        private void CancelValueScan()
        {
            valueScan?.Dispose();
            valueScan = null;
            ValueColumn.Header = "Значение";
        }


        // Fills the dropdown with the model values that match what is typed; ItemsSource swaps must not clobber the text.
        private void ShowValueSuggestions(ComboBox comboBox, bool openDropDown)
        {
            if (!(comboBox.DataContext is ConditionModel condition))
            {
                return;
            }

            List<string> all = GetValueSuggestions(comboBox, condition);
            // Clear stale suggestions while a different property is being scanned.
            if (all == null && comboBox.ItemsSource == null) return;

            UpdateSuggestions(comboBox, text =>
            {
                if (condition.TypedQuery != null) condition.TypedQuery = text;
                comboBox.ItemsSource = all == null ? null
                    : new ObservableCollection<string>(
                        SuggestionList.FilterSuggestions(all, condition.TypedQuery, GetShownLimit(condition)));
            }, openDropDown);
        }


        private ExpressionNode<ConditionModel> GetBoxFilter(ConditionModel condition)
        {
            return condition.TypedQuery == null
                ? null
                : NavisSearchHelper.GetSuggestionFilter(Conditions, condition);
        }


        private static int GetShownLimit(ConditionModel condition) =>
            condition.TypedQuery == null ? MaxValueSuggestions : MaxShownSuggestions;


        private void SearchValueTextChanged(object sender, TextChangedEventArgs args)
        {
            // Only react to typing: programmatic text changes and picking a suggestion must not reopen the list.
            if (updatingSuggestions
                || !(sender is ComboBox comboBox)
                || !(comboBox.DataContext is ConditionModel condition)
                || !comboBox.IsKeyboardFocusWithin
                || (comboBox.SelectedItem is string picked && picked == comboBox.Text))
            {
                return;
            }

            condition.TypedQuery = comboBox.Text ?? string.Empty;
            ShowValueSuggestions(comboBox, true);
        }


        private void SearchValueDropDownOpened(object sender, EventArgs args)
        {
            // Opened by the user (arrow, F4), not by the typing above.
            if (!updatingSuggestions && sender is ComboBox comboBox && comboBox.DataContext is ConditionModel condition)
            {
                condition.TypedQuery = null;
                ShowValueSuggestions(comboBox, false);
            }
        }


        private void RemoveCondition_Click(object sender, RoutedEventArgs args)
        {
            if (!(sender is FrameworkElement button) || !(button.DataContext is ConditionModel row)) return;
            int index = Conditions.IndexOf(row);
            if (index >= 0) SearchExpression.RemoveRow(Conditions, index);
        }


        private void OpenBracket_Click(object sender, RoutedEventArgs args)
        {
            if (sender is FrameworkElement button && button.DataContext is ConditionModel row)
                row.OpenBrackets = SearchExpression.NextBracketCount(row.OpenBrackets, Conditions.Count);
        }


        private void CloseBracket_Click(object sender, RoutedEventArgs args)
        {
            if (sender is FrameworkElement button && button.DataContext is ConditionModel row)
                row.CloseBrackets = SearchExpression.NextBracketCount(row.CloseBrackets, Conditions.Count);
        }


        // A cleared list reports no old rows: they keep the handler, but nothing changes them any more.
        private void ConditionsChanged(object sender, NotifyCollectionChangedEventArgs args)
        {
            if (args.OldItems != null)
                foreach (ConditionModel row in args.OldItems) row.PropertyChanged -= ConditionChanged;
            if (args.NewItems != null)
                foreach (ConditionModel row in args.NewItems) row.PropertyChanged += ConditionChanged;
            UpdateSearchFormula();
        }


        private void ConditionChanged(object sender, PropertyChangedEventArgs args) => UpdateSearchFormula();


        // The formula as the rows read, or why their brackets cannot be searched.
        private void UpdateSearchFormula()
        {
            SearchFormulaPanel.Visibility = Conditions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            SearchExpression.Parse(Conditions, out string error);
            SearchFormula.Text = error ?? SearchExpression.FormatRows(Conditions, DescribeCondition);
            if (error == null) SearchFormula.ClearValue(TextBlock.ForegroundProperty);
            else SearchFormula.Foreground = Brushes.Firebrick;
            UpdateIsolateButton();
        }


        private string DescribeCondition(ConditionModel row)
        {
            if (!row.IsValidCondition() || propertiesByName == null
                || !propertiesByName.TryGetValue(row.SelectedDataPropertyName, out DataProperty property))
                return "…";
            // Named as the list names it: two properties may share a display name.
            object name = propertyLabels.Convert(property, typeof(string), null, CultureInfo.CurrentCulture);
            return $"{name} {ComparisonLabelConverter.Label(row.SearchConditionComparison).ToLower()} «{row.ConditionValue}»";
        }


        private void Search_Click(object sender, RoutedEventArgs args)
        {
            RunOverConditions("Search", "Поиск и сохранение заготовки", properties =>
            {
                // Hiding the matches of an isolated view would leave nothing on screen.
                RestoreIsolation();
                var (saved, presets, presetExisted, matchCount) = NavisSearchHelper.SearchByConditions(activeDocument, Conditions, properties);
                string status = presetExisted ? "Заготовка уже сохранена" : "Заготовка сохранена";
                PresetList.ItemsSource = presets;
                // The editor already contains the saved rows. Keep its bindings and suggestion state.
                PresetList.SelectionChanged -= PresetChanged;
                try
                {
                    PresetList.SelectedItem = saved;
                }
                finally
                {
                    PresetList.SelectionChanged += PresetChanged;
                }
                // The rows did not change, but they are saved now.
                UpdateIsolateButton();
                SearchStatus.Text = $"Найдено: {matchCount}. {status}.";
            });
        }

        private void Isolate_Click(object sender, RoutedEventArgs args)
        {
            if (hiddenBeforeIsolation != null)
            {
                RestoreView();
                return;
            }

            RunOverConditions("Isolate", "Изолирование найденного", properties =>
            {
                var (matchCount, hiddenBefore) = NavisSearchHelper.IsolateByConditions(activeDocument, Conditions, properties);
                if (hiddenBefore != null) RememberIsolation(activeDocument, hiddenBefore);
                SearchStatus.Text = matchCount == 0
                    ? "Ничего не найдено — вид не изменён."
                    : $"Изолировано: {matchCount}. Остальные элементы скрыты.";
            });
        }

        private void RunOverConditions(string logName, string errorCaption, Action<Dictionary<string, DataProperty>> command)
        {
            if (activeDocument == null || Conditions.Count == 0 || !operations.TryEnter(PaneOperation.Searching))
            {
                LogManager.Warn(nameof(MainUserControl),
                    $"{logName} ignored: document={(activeDocument == null ? "null" : "set")}, conditions={Conditions.Count}, active={operations.Active}.");
                return;
            }

            try
            {
                SearchStatus.ClearValue(TextBlock.TextProperty);
                var properties = TryGetSearchProperties();
                if (properties != null) command(properties);
            }
            catch (CanceledOperationException)
            {
                LogManager.Info(nameof(MainUserControl), $"{logName} by properties was canceled by the user.");
            }
            catch (Exception ex)
            {
                ShowCommandError(errorCaption, ex);
            }
            finally
            {
                operations.Exit();
                StartSearchPropertiesLoad();
            }
        }

        private static void ShowCommandError(string caption, Exception error)
        {
            LogManager.Error(nameof(MainUserControl), $"Command failed: {caption}", error);
            MessageBox.Show(NavisApplication.Gui.MainWindow, error.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }


        private void LoadConditionsXml_Click(object sender, RoutedEventArgs args)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Filter = "XML (*.xml)|*.xml";
                dialog.Title = "Наборы поиска (selectionset)";
                if (dialog.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    List<string> skipped = new List<string>();
                    List<ConditionModel> rows = ClashTemplateImporter.ReadSearchConditions(
                        activeDocument.Units, dialog.FileName, new HashSet<string>(PropertyDataCollection.Select(property => property.Name)), skipped);
                    if (rows.Count == 0)
                    {
                        throw new InvalidOperationException("Нет подходящих условий поиска (selectionset)."
                            + (skipped.Count > 0 ? "\n" + string.Join("\n", skipped) : string.Empty));
                    }

                    if (Conditions.Count == 1 && string.IsNullOrEmpty(Conditions[0].SelectedDataPropertyName)
                        && string.IsNullOrEmpty(Conditions[0].ConditionValue))
                        Conditions.Clear();
                    rows.ForEach(Conditions.Add);
                    if (skipped.Count > 0)
                    {
                        MessageBox.Show(NavisApplication.Gui.MainWindow, "Пропущено:\n" + string.Join("\n", skipped),
                            "Загрузка условий", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
                catch (Exception ex)
                {
                    ShowCommandError("Загрузка условий", ex);
                }
            }
        }


        private void PresetChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!(PresetList.SelectedItem is SearchPreset preset)) return;
            SearchStatus.ClearValue(TextBlock.TextProperty);
            Conditions.Clear();
            foreach (var row in preset.Rows) Conditions.Add(row.Copy());
        }

        private void NewPreset_Click(object sender, RoutedEventArgs args)
        {
            SearchStatus.ClearValue(TextBlock.TextProperty);
            PresetList.SelectedIndex = -1;
            Conditions.Clear();
            Conditions.Add(new ConditionModel());
        }

        private void DeletePreset_Click(object sender, RoutedEventArgs args)
        {
            if (!(PresetList.SelectedItem is SearchPreset preset)) return;
            if (MessageBox.Show(NavisApplication.Gui.MainWindow, $"Удалить заготовку «{preset.Name}»?",
                "Исключения", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            try
            {
                PresetList.ItemsSource = SearchPreset.Delete(preset.Name, NavisSearchHelper.ReservedNames(activeDocument));
                SearchStatus.ClearValue(TextBlock.TextProperty);
                Conditions.Clear();
                if (PresetList.Items.Count > 0) PresetList.SelectedIndex = 0;
                else Conditions.Add(new ConditionModel());
            }
            catch (Exception ex)
            {
                ShowCommandError("Удаление заготовки", ex);
            }
        }

        #endregion
    }
}
