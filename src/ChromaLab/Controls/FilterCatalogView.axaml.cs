/*
 * Copyright 2026 Ho Tzin Mein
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

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ChromaLab.Filters;
using ChromaLab.Services;

namespace ChromaLab.Controls;

public partial class FilterCatalogView : UserControl
{
    private readonly List<(Button Button, string Id)> _entryControls = [];
    private readonly HashSet<string> _expandedGroups = new(StringComparer.Ordinal);
    private bool _enabled = true;
    private string _query = "";
    private string? _selectedId;
    private string? _chip; // null = All
    private bool _chipsBuilt;

    public FilterCatalogView()
    {
        InitializeComponent();
        // Default: first catalog group open so the rail isn't a wall of headers.
        if (FilterCatalog.GroupOrder.Count > 0)
            _expandedGroups.Add(FilterCatalog.GroupOrder[0]);

        SearchBox.TextChanged += (_, _) =>
        {
            _query = SearchBox.Text?.Trim() ?? "";
            ClearSearchButton.IsVisible = !string.IsNullOrEmpty(_query);
            Rebuild();
        };
        ClearSearchButton.Click += (_, _) => ClearSearch();
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            if (string.IsNullOrEmpty(SearchBox.Text))
                return;
            ClearSearch();
            e.Handled = true;
        };
        Rebuild();
    }

    /// <summary>
    /// Raised when the user picks a catalog entry.
    /// </summary>
    public event EventHandler<FilterEntry>? FilterChosen;

    /// <summary>
    /// Enables or disables all filter entry buttons.
    /// </summary>
    public void SetEntriesEnabled(bool enabled)
    {
        _enabled = enabled;
        foreach (var (control, _) in _entryControls)
            control.IsEnabled = enabled;
    }

    /// <summary>
    /// Marks the currently inspected parametric filter (or clears selection).
    /// </summary>
    public void SetSelectedEntry(string? id)
    {
        _selectedId = id;
        foreach (var (button, entryId) in _entryControls)
            UiHelpers.SetSelectedClass(button, entryId == _selectedId);
    }

    /// <summary>
    /// Focuses the search box (e.g. Ctrl/Cmd+F).
    /// </summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>
    /// Clears the search query and rebuilds the catalog list.
    /// </summary>
    public void ClearSearch()
    {
        SearchBox.Text = "";
        _query = "";
        ClearSearchButton.IsVisible = false;
        Rebuild();
    }

    private void EnsureChips()
    {
        if (_chipsBuilt)
            return;
        _chipsBuilt = true;

        ChipsHost.Children.Add(BuildChip(null, "All"));
        foreach (var category in FilterCatalog.ChipCategories)
            ChipsHost.Children.Add(BuildChip(category, ShortChipLabel(category)));
        RefreshChipSelection();
    }

    private static string ShortChipLabel(string category) =>
        category switch
        {
            "Sharpen & edges" => "Sharpen",
            _ => category,
        };

    private Button BuildChip(string? chip, string label)
    {
        var button = new Button
        {
            Content = label,
            Classes = { "filter-chip" },
            Tag = chip ?? "",
            Padding = new Avalonia.Thickness(8, 4),
            Margin = new Avalonia.Thickness(0, 0, 4, 4),
            FontSize = 11,
            MinHeight = 26,
        };
        button.Click += (_, _) =>
        {
            _chip = chip;
            if (chip is not null)
            {
                foreach (var group in FilterCatalog.GroupOrder)
                {
                    if (FilterCatalog.GroupMatchesChip(group, chip))
                        _expandedGroups.Add(group);
                }
            }

            RefreshChipSelection();
            Rebuild();
        };
        return button;
    }

    private void RefreshChipSelection()
    {
        foreach (var child in ChipsHost.Children)
        {
            if (child is not Button button)
                continue;
            var tag = button.Tag as string ?? "";
            var selected = _chip is null ? tag.Length == 0 : tag == _chip;
            UiHelpers.SetSelectedClass(button, selected);
        }
    }

    private void Rebuild()
    {
        EnsureChips();
        GroupsHost.Children.Clear();
        _entryControls.Clear();

        var query = _query;
        var searching = !string.IsNullOrEmpty(query);
        var any = false;

        foreach (var group in FilterCatalog.GroupsByOrder())
        {
            if (!FilterCatalog.GroupMatchesChip(group.Key, _chip))
                continue;

            var entries = searching
                ? group
                    .Where(e =>
                        e.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || e.Group.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || e.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                    )
                    .ToList()
                : group.ToList();
            if (entries.Count == 0)
                continue;

            any = true;
            var expanded = searching || _expandedGroups.Contains(group.Key);
            GroupsHost.Children.Add(BuildGroupBlock(group.Key, entries, expanded));
        }

        if (!any)
        {
            GroupsHost.Children.Add(
                new TextBlock
                {
                    Text = searching ? "No matching filters" : "No filters in this category",
                    FontSize = 12,
                    Opacity = 0.55,
                    Margin = new Avalonia.Thickness(8, 12, 8, 0),
                    TextWrapping = TextWrapping.Wrap,
                }
            );
        }
    }

    private Control BuildGroupBlock(string groupKey, List<FilterEntry> entries, bool expanded)
    {
        var block = new StackPanel { Spacing = 2 };

        var muted = this.FindResource("IconMutedBrush") as IBrush;
        var chevron = new LabIcon
        {
            Kind = expanded ? "chevron-down" : "chevron-right",
            Size = 12,
            Foreground = muted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var chevronHost = new Border
        {
            Child = chevron,
            Margin = new Avalonia.Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Width = 14,
        };
        DockPanel.SetDock(chevronHost, Dock.Left);

        var title = new TextBlock
        {
            Text = $"{groupKey}  ·  {entries.Count}",
            Classes = { "section-label" },
            Margin = new Avalonia.Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var headerRow = new DockPanel { LastChildFill = true };
        headerRow.Children.Add(chevronHost);
        headerRow.Children.Add(title);

        var header = new Button
        {
            Classes = { "filter-group" },
            Content = headerRow,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Avalonia.Thickness(4, 5),
        };

        var entriesPanel = new StackPanel { Spacing = 2, IsVisible = expanded };
        foreach (var entry in entries)
        {
            var label = entry.HasParams ? entry.DisplayName + "…" : entry.DisplayName;
            var button = new Button
            {
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Avalonia.Thickness(8, 6),
                Classes = { "catalog-entry" },
                IsEnabled = _enabled,
                [ToolTip.TipProperty] = entry.HasParams
                    ? $"{entry.DisplayName} — adjust in inspector"
                    : entry.DisplayName,
            };
            UiHelpers.SetSelectedClass(button, entry.Id == _selectedId);
            var captured = entry;
            button.Click += (_, _) => FilterChosen?.Invoke(this, captured);
            entriesPanel.Children.Add(button);
            _entryControls.Add((button, entry.Id));
        }

        header.Click += (_, _) =>
        {
            if (_expandedGroups.Contains(groupKey))
                _expandedGroups.Remove(groupKey);
            else
                _expandedGroups.Add(groupKey);
            Rebuild();
        };

        block.Children.Add(header);
        block.Children.Add(entriesPanel);
        return block;
    }
}
